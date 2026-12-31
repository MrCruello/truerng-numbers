"use strict";
const $ = (tag, props = {}, ...children) => {
  const e = Object.assign(document.createElement(tag), props);
  e.append(...children);
  return e;
};

async function api(method, path, body) {
  let r;
  try {
    r = await fetch("api/" + path, { method, headers: { "X-TrueRng": "1", ...(body && { "Content-Type": "application/json" }) }, body: body && JSON.stringify(body) });
  } catch { throw new Error("The app can't be reached. Check that it is running."); }
  if (r.ok) return r;
  let text = `The request failed (${r.status}).`;
  try { text = (await r.json()).error || text; } catch { /* an error page from the proxy */ }
  throw Object.assign(new Error(text), { status: r.status });
}
const json = async (...a) => (await api(...a)).json();

// Fields: [option name, label, kind, start value, extras]. The option names are those of the command line.
const num = (name, label, value, min, max, extra) => ({ name, label, kind: "number", value, min, max, ...extra });
const text = (name, label, value, extra) => ({ name, label, kind: "text", value, ...extra });
const pick = (name, label, choices, extra) => ({ name, label, kind: "select", choices, ...extra });
const check = (name, label, value, extra) => ({ name, label, kind: "check", value, ...extra });
const hint = (label, extra) => ({ kind: "hint", label, ...extra });
const wide = { wide: true };

function sections(c) {
  const is = (field, ...values) => ({ when: v => values.includes(v[field]) });
  const count = n => num("count", "How many", n, 1, 10000);
  return [
    { id: "integers", title: "Integers", command: () => "int", fields: [
      text("min", "Minimum", "1"), text("max", "Maximum", "100"), count(10), check("unique", "No repeats"), check("sort", "Sort results"),
      hint("Both ends are included. Numbers can be of any size, up to 4096 bits.")] },
    { id: "decimals", title: "Decimals", command: () => "decimal", fields: [
      pick("shape", "Distribution", [["uniform", "Uniform"], ["normal", "Normal (bell curve)"], ["exponential", "Exponential"]], wide),
      text("min", "Minimum", "0", is("shape", "uniform")), text("max", "Maximum", "1", is("shape", "uniform")),
      text("mean", "Mean", "0", is("shape", "normal")), text("sd", "Standard deviation", "1", is("shape", "normal")),
      text("rate", "Rate (1 ÷ mean)", "1", is("shape", "exponential")), num("places", "Decimal places", 6, 0, 28), count(10)] },
    { id: "games", title: "Games & lottery", nav: "Games", command: v => v._kind, fields: [
      pick("_kind", "Game", [["dice", "Dice"], ["coin", "Coin flips"], ["cards", "Cards"], ["lottery", "Lottery"]], wide),
      text("roll", "Dice, such as d20, 2d6 or 3d6+2", "2d6", { ...is("_kind", "dice"), ...wide }),
      num("deal", "Cards to deal", 5, 1, 54, is("_kind", "cards")), check("jokers", "Include two jokers", false, is("_kind", "cards")),
      pick("game", "Game rules", [...c.lotteries, ["", "Custom"]], { ...is("_kind", "lottery"), ...wide }),
      ...[["pick", "Numbers to pick", 6], ["pool", "From 1 to", 49], ["bonus", "Bonus numbers", 0], ["bonus-pool", "Bonus from 1 to", 10]]
        .map(([n, l, v]) => num(n, l, v, n === "bonus" ? 0 : 1, 1000, { when: x => x._kind === "lottery" && x.game === "" })),
      hint("Lotteries change their rules now and then. Check the format, or use Custom.", is("_kind", "lottery")), count(10)] },
    { id: "keys", title: "Keys & passwords", nav: "Keys", describe: v => ["password", "diceware"].includes(v._kind), command: v => ["hex", "base64", "binary"].includes(v._kind) ? "bytes" : v._kind,
      extra: v => ["hex", "base64", "binary"].includes(v._kind) ? { encoding: v._kind } : {}, fields: [
      pick("_kind", "Kind", [["password", "Password"], ["diceware", "Diceware passphrase"], ["pin", "PIN"], ["hex", "Hex bytes"], ["base64", "Base64 bytes"], ["binary", "Binary bytes"], ["uuid", "UUID"]], wide),
      num("length", "Length", 20, 1, 1024, is("_kind", "password")),
      ...[["no-lower", "Lower case (a–z)"], ["no-upper", "Upper case (A–Z)"], ["no-digits", "Digits (0–9)"], ["no-symbols", "Symbols (!#$…)"]].map(([n, l]) => check(n, l, true, { invert: true, ...is("_kind", "password") })),
      check("avoid-lookalikes", "Avoid look-alikes (I l 1 O 0)", false, is("_kind", "password")), check("any-mix", "Include every chosen kind", true, { invert: true, ...is("_kind", "password") }),
      pick("lang", "Word list", [...c.languages, ["", "Your own list…"]], { ...is("_kind", "diceware"), ...wide }),
      { name: "wordlist", label: "Word list file: UTF-8 text, one word per line", kind: "file", ...wide, when: v => v._kind === "diceware" && v.lang === "" },
      num("words", "Words", 6, 1, 100, is("_kind", "diceware")),
      pick("separator", "Between words", [["space", "Space"], ["hyphen", "Hyphen (-)"], ["dot", "Dot (.)"], ["none", "None"]], is("_kind", "diceware")),
      check("capitalise", "Capitalise each word", false, is("_kind", "diceware")),
      num("length", "Digits", 6, 1, 64, is("_kind", "pin")), num("length", "Bytes", 32, 1, 1 << 20, is("_kind", "hex", "base64", "binary")), count(1),
      hint("Results are not logged or kept. Copied text stays on your clipboard.")] },
    { id: "primes", title: "Primes & big integers", nav: "Primes", command: () => "prime", extra: v => ({ ...(v._kind === "integer" && { integer: "" }), ...(v._base === "hex" && { hex: "" }) }), fields: [
      pick("_kind", "Kind", [["prime", "Prime number"], ["integer", "Any integer of that length"]], wide),
      num("bits", "Length in bits (8–4096 for primes)", 256, 1, 4096, wide), pick("_base", "Show as", [["decimal", "Decimal"], ["hex", "Hexadecimal"]]), count(1)] },
    { id: "noise", title: "White noise", go: "Create file", command: () => "noise", describe: () => true, file: true,
      extra: v => ({ length: `${v._h || 0}:${v._m || 0}:${v._s || 0}`, ...(v._channels === "2" && { stereo: "" }), ...(v._mode === "fast" && { fast: "" }) }), fields: [
      num("_h", "Hours", 0, 0, 23, { small: true }), num("_m", "Minutes", 0, 0, 59, { small: true }), num("_s", "Seconds", 30, 0, 59, { small: true }),
      pick("format", "Format", [["wav", "WAV (exact samples)"], ["flac", "FLAC (exact samples)"], ["mp3", "MP3 (smaller, lossy)"]], wide),
      pick("rate", "Sample rate", c.rates.map(r => [String(r), r + " Hz"]), { value: "44100", ...is("format", "wav", "flac") }),
      pick("rate", "Sample rate", c.mp3Rates.map(r => [String(r), r + " Hz"]), { value: "44100", ...is("format", "mp3") }),
      pick("kbps", "Bitrate", c.bitrates.map(b => [String(b), b + " kbps"]), { value: "192", ...is("format", "mp3") }),
      pick("_channels", "Channels", [["1", "Mono"], ["2", "Stereo"]]), pick("shape", "Sample shape", [["uniform", "Uniform"], ["gaussian", "Gaussian"]]),
      num("volume", "Peak volume, %", 50, 1, 100), pick("_mode", "Randomness", [["true", "True random (slower)"], ["fast", "Fast (hardware-seeded)"]], wide)],
      notes: ["The stick makes the file first, then you download it. You can close this page meanwhile: come back in the same browser to collect the file within an hour of it being ready.",
        "Fast mode stretches the stick's entropy. It sounds identical, but it is hardware-seeded, not true random.",
        "White noise is louder than it looks. Start playback at a low volume."] },
    { id: "pad", title: "One-time pad", go: "Create pad", command: () => "otp", describe: () => true, file: true,
      extra: v => ({ ...(v._layout === "single" && { single: "" }), ...(v._type === "text" && { text: "" }) }), fields: [
      num("pages", "Pages", 50, 1, 1000), num("lines", "Lines per page", 10, 1, 60), num("groups", "Groups of 5 per line", 5, 1, 12), pick("paper", "Paper", [["a4", "A4"], ["letter", "Letter"]]),
      pick("charset", "Characters", [["letters", "Letters A–Z"], ["digits", "Digits 0–9"], ["hex", "Hex 0–F"]], wide),
      pick("_layout", "Layout", [["booklet", "Fold-and-staple booklet"], ["single", "Full pages"]], wide), pick("_type", "File type", [["pdf", "PDF, ready to print"], ["text", "Plain text"]], wide),
      check("no-work-rows", "Blank rows for working by hand", true, { invert: true }), check("no-reference", "Instructions and table", true, { invert: true }),
      check("one-sided", "Leave the back of each page blank"), check("reply-pair", "Second pad for replies")],
      notes: ["A pad made here is only as secret as everything it passes through: this connection, your reverse proxy, this browser's downloads folder and any backup of it. For messages that matter, make the pad on the PC with the stick instead.",
        "You get two matching files: OUT for the person sending and IN for the person receiving. With replies on, you get a second pair.",
        "Printing a booklet: print double-sided, flip on the short edge, then fold and staple the stack.",
        "Use every page once, then destroy it."] },
    { id: "device", title: "Device", go: "Run self-test", command: () => "selftest", fields: [
      hint("The self-test checks for faults in the stick's data and the final output, and takes under a minute.")] },
  ];
}

let demo = false, serial = 0;
const friendly = s => s < 60 ? `${Math.ceil(s)} s` : s < 3600 ? `${Math.floor(s / 60)} min ${Math.floor(s % 60)} s` : `${Math.floor(s / 3600)} h ${Math.floor(s % 3600 / 60)} min`;

function build(section) {
  const fields = section.fields.map(f => ({ ...f }));
  const form = $("form", { noValidate: true }), box = $("div", { className: "fields" });
  for (const f of fields) {
    if (f.kind === "hint") { f.row = $("p", { className: "hint", textContent: f.label }); box.append(f.row); continue; }
    const id = "f" + ++serial;
    if (f.kind === "select") {
      f.input = $("select", { id }, ...f.choices.map(([v, l]) => $("option", { value: v, textContent: l })));
      if (f.value !== undefined) f.input.value = f.value;
    } else if (f.kind === "check") f.input = $("input", { id, type: "checkbox", checked: !!f.value });
    else if (f.kind === "file") f.input = $("input", { id, type: "file", accept: ".txt,.asc,.wordlist,text/plain" });
    else f.input = $("input", { id, type: f.kind, value: f.value, autocomplete: "off", ...(f.kind === "number" && { min: f.min, max: f.max, step: 1, inputMode: "numeric" }) });
    const label = $("label", { htmlFor: id, textContent: f.label });
    f.row = f.kind === "check" ? $("label", { className: "check", htmlFor: id }, f.input, f.label) : $("div", { className: "field" + (f.wide ? " wide" : "") }, label, f.input);
    if (f.small) f.row.style.flexBasis = "80px";
    box.append(f.row);
  }
  const summary = $("p", { className: "hint", ariaLive: "polite" }), message = $("p", { className: "message", role: "status" }), bar = $("progress", { max: 1, hidden: true, ariaLabel: "Progress" });
  const go = $("button", { className: "go", textContent: section.go || "Generate" }), cancel = $("button", { type: "button", textContent: "Cancel", hidden: true });
  form.append(box, summary, $("div", { className: "actions" }, go, cancel), bar, message);
  const root = $("section", { id: section.id, hidden: true }, $("h1", { textContent: section.title }), form);
  // The server names settings as the command line does; show the label the visitor sees instead.
  const plain = t => t.replace(/"([a-z-]+)"/g, (all, name) => { const f = shown(values()).find(x => x.name === name); return f ? `"${f.label}"` : all; });
  const say = (t, error) => { message.textContent = plain(t); message.className = "message" + (error ? " error" : ""); };

  const values = () => {
    const v = {};
    for (const f of fields) if (f.name?.startsWith("_") || ["shape", "format", "game", "lang"].includes(f.name)) v[f.name] = f.input.value;
    return v;
  };
  const shown = v => fields.filter(f => !f.when || f.when(v));
  async function request() {
    const v = values(), options = { ...(section.extra?.(v)) };
    for (const f of shown(v)) {
      if (!f.input || f.name.startsWith("_")) continue;
      if (f.kind === "check") { if (f.input.checked !== !!f.invert) options[f.name] = ""; }
      else if (f.kind === "file") {
        const file = f.input.files[0];
        if (!file) throw new Error("Choose a word list file first.");
        if (file.size > 4 << 20) throw new Error("That file is too large to be a word list (over 4 MB).");
        try { options[f.name] = new TextDecoder("utf-8", { fatal: true }).decode(await file.arrayBuffer()); }
        catch { throw new Error("The word list must be saved as UTF-8 text."); }
      } else if (f.name === "game" || f.name === "lang") { if (f.input.value) options[f.name] = f.input.value; }
      else {
        const t = f.input.value.trim();
        if (!t) throw new Error(`Enter a value for ${f.label}.`);
        // A single comma is accepted as a decimal separator, as typed in many countries.
        options[f.name] = f.kind === "text" && section.id === "decimals" ? t.replace(",", ".") : t;
      }
    }
    return { command: section.command(v), options };
  }

  let latest = 0, timer;
  function update() {
    const v = values();
    for (const f of fields) f.row.hidden = !!f.when && !f.when(v);
    const mine = ++latest;
    clearTimeout(timer);
    if (!section.describe?.(v)) { summary.textContent = ""; return; }
    timer = setTimeout(async () => {
      let t;
      try { t = (await json("POST", "check", await request())).text; } catch (e) { t = plain(e.message); }
      if (mine === latest) summary.textContent = t;
    }, 200);
  }
  form.addEventListener("input", update);

  let show = () => {};
  if (!section.file) {
    let result = { values: [] };
    const info = $("span"), pre = $("pre", { tabIndex: 0, ariaLabel: "Results" }), eol = "\r\n";
    const act = (label, f) => $("button", { type: "button", textContent: label, disabled: true, onclick: f });
    const save = (ext, body) => {
      const a = $("a", { href: URL.createObjectURL(new Blob([body], { type: "text/plain;charset=utf-8" })), download: `${result.demo ? "DEMO-" : ""}random.${ext}` });
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    };
    const mark = () => result.demo ? "# DEMO - simulated data, not from a TrueRNG3 stick" + eol : "";
    const buttons = [
      act("Copy", async () => {
        try { await navigator.clipboard.writeText(result.values.join("\n")); say("Copied."); }
        catch { getSelection().selectAllChildren(pre); say("The browser didn't allow copying. The results are selected, so press Ctrl+C."); }
      }),
      act("Save text", () => save("txt", mark() + result.values.map(x => x + eol).join(""))),
      ...(section.id === "device" ? [] : [act("Save CSV", () => save("csv", "\uFEFF" + mark() + "index,value" + eol +
        result.values.map((x, i) => `${i + 1},${/[,"\r\n ]/.test(x) ? `"${x.replaceAll('"', '""')}"` : x}${eol}`).join("")))]),
      act("Clear", () => { show({ values: [] }); say(""); }),
    ];
    show = r => {
      result = r;
      pre.textContent = r.values.join("\n");
      info.textContent = r.values.length ? `${r.demo ? "DEMO, simulated: " : ""}${r.values.length.toLocaleString("en")} result${r.values.length === 1 ? "" : "s"}` : "";
      for (const b of buttons) b.disabled = !r.values.length;
    };
    root.append($("div", { className: "out" }, $("div", { className: "bar" }, info, $("div", { className: "actions" }, ...buttons)), pre));
  } else root.append($("div", { className: "notes" }, ...section.notes.map(t => $("p", { textContent: t }))));

  const key = "truerng-" + section.id;   // remembers an audio file being made, not any result
  const remember = id => { try { id ? localStorage.setItem(key, id) : localStorage.removeItem(key); } catch { /* private mode */ } };
  let current = null;

  async function follow(id) {
    current = id;
    go.disabled = true;
    cancel.hidden = false;
    bar.hidden = false;
    bar.removeAttribute("value");
    let first = null;   // for the time left, measured from when this page started watching
    try {
      for (let failures = 0; ;) {
        let job;
        try { job = await json("GET", "jobs/" + id); failures = 0; }
        catch (e) {
          // A phone changing network, or a proxy restarting, shouldn't lose a long job.
          if (e.status === 404 || ++failures > 30) throw e;
          await new Promise(r => setTimeout(r, 2000));
          continue;
        }
        if (current !== id) return;
        if (job.state === "done") {
          if (section.file) await fetchFile(id, job.file);
          else { show(await json("GET", `jobs/${id}/result`)); say(section.id === "device" ? "Self-test finished." : ""); }
          return;
        }
        if (job.state === "failed") throw new Error(job.error);
        if (job.state === "cancelled") { say("Cancelled."); remember(null); return; }
        const p = job.progress, now = Date.now() / 1000;
        if (p > 0 && !first) first = { p, now };
        const rate = first && now - first.now > 3 ? (p - first.p) / (now - first.now) : 0;
        if (p > 0) bar.value = p;
        say(job.state === "waiting" ? "Waiting for the stick to be free…" : p > 0 && section.id === "noise" ? `${Math.floor(p * 100)}%${rate > 0 ? `, about ${friendly((1 - p) / rate)} left` : ""}` : "Working…");
      }
    } catch (e) {
      if (current === id) { say(e.message, true); remember(null); }
    } finally {
      if (current === id) { current = null; go.disabled = false; cancel.hidden = bar.hidden = true; }
      status();
    }
  }

  async function fetchFile(id, name) {
    if (section.id === "noise") {
      // Audio can be large, so the browser saves it directly instead of holding it in memory.
      const link = $("a", { href: `api/jobs/${id}/result`, download: name, textContent: "Download " + name });
      link.addEventListener("click", () => { remember(null); setTimeout(() => say("Download started. The copy on the PC with the stick is deleted once it has been sent."), 100); });
      message.className = "message";
      message.replaceChildren("Your file is ready: ", link);
      return;
    }
    const blob = await (await api("GET", `jobs/${id}/result`)).blob();
    const a = $("a", { href: URL.createObjectURL(blob), download: name });
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 10000);
    say(`Saved ${name} in your downloads.`);
  }

  form.addEventListener("submit", async e => {
    e.preventDefault();
    if (current) return;
    say("");
    go.disabled = true;
    try {
      const { id } = await json("POST", "jobs", await request());
      if (section.id === "noise") remember(id);
      await follow(id);
    } catch (e) { say(e.message, true); go.disabled = false; }
  });
  cancel.addEventListener("click", async () => {
    const id = current;
    current = null;
    remember(null);
    go.disabled = false;
    cancel.hidden = bar.hidden = true;
    say("Cancelled.");
    if (id) try { await api("DELETE", "jobs/" + id); } catch { /* it is forgotten by itself */ }
  });

  update();
  if (section.id === "noise") { let id; try { id = localStorage.getItem(key); } catch { /* private mode */ } if (id) follow(id); }
  return { root, update };
}

const line = document.getElementById("status"), stop = document.getElementById("stop");
async function status() {
  try {
    const s = await json("GET", "status");
    if (s.demo !== demo) { demo = s.demo; document.getElementById("demo").hidden = !demo; }
    line.textContent = s.source + (s.running ? ` | Busy: ${s.running}${s.progress > 0 ? `, ${Math.floor(s.progress * 100)}%` : ""}` : "") + (s.waiting ? `, ${s.waiting} waiting` : "") + ` | Version ${s.version}`;
    stop.hidden = !s.running;
  } catch (e) { line.textContent = e.message; stop.hidden = true; }
}
stop.addEventListener("click", async () => {
  if (!confirm("Stop the running job? It may have been started by someone else.")) return;
  try { await api("POST", "stop"); } catch { /* shown by the next status check */ }
  status();
});

(async () => {
  const main = document.getElementById("main"), nav = document.getElementById("nav");
  let choices;
  try { choices = await json("GET", "choices"); }
  catch (e) { main.replaceChildren($("p", { className: "message error", textContent: e.message })); line.textContent = ""; return; }
  const all = sections(choices).map(s => ({ ...s, ...build(s) }));
  main.replaceChildren(...all.map(s => s.root));
  nav.append(...all.map(s => $("a", { href: "#" + s.id, textContent: s.nav || s.title })));
  function open() {
    const now = all.find(s => "#" + s.id === location.hash) || all[0];
    for (const [i, s] of all.entries()) {
      s.root.hidden = s !== now;
      if (s === now) { nav.children[i].setAttribute("aria-current", "page"); nav.children[i].scrollIntoView({ block: "nearest", inline: "nearest" }); }
      else nav.children[i].removeAttribute("aria-current");
    }
    document.title = now.title + " - TrueRNG Numbers";
    scrollTo(0, 0);
  }
  addEventListener("hashchange", open);
  open();
  await status();
  setInterval(() => { if (!document.hidden) status(); }, 3000);
})();
