// The web interface: what plays, the playlist, and where the other views hang in.

import { follow, get, onSignedOut, post, put, remove } from "/server.js";
import { $, attempt, clock, h, icon, say, seconds, span } from "/page.js";
import { Fall } from "/fall.js";
import { commandsView, operatorView, setupView, settingsView } from "/settings.js";

/** The bots by their ID, as the server told last. */
let bots = new Map();
/** The ID of the bot that is shown. */
let shown = localStorage.getItem("bot");
let events = null;
let status = null;
/** Whether the admin is signed in. An operator controls the music; the server refuses everything else. */
let isAdmin = false;
/** When the position of the shown bot was told, to go on counting from there. */
let heardAt = 0;
let found = null;
let history = [];
let wholeHistory = false;
let view = "";

const fall = new Fall($("seek"), $("seek").querySelector("canvas"));
const loginFall = new Fall($("login").querySelector("canvas"), $("login").querySelector("canvas"));

const bot = () => bots.get(shown);
const path = rest => `/bots/${shown}${rest}`;

// Signing in

async function start() {
	const account = await get("/account").catch(problem => {
		if (problem.status !== 401)
			say(problem.message, true);
		return null;
	});
	if (account)
		enter(account);
	else
		showLogin();
}

async function showLogin() {
	events?.stop();
	events = null;
	$("app").hidden = true;
	$("login").hidden = false;
	$("login-problem").textContent = "";
	document.title = "Fossegrim";
	loginFall.show(0.62, true);
	$("login-name").focus();
	const { passwordSet } = await get("/status").catch(() => ({}));
	if (passwordSet === false)
		$("login-problem").textContent = "No password is set yet. Run this on the server: sudo fossegrim-server set-password";
}

$("login-form").addEventListener("submit", async event => {
	event.preventDefault();
	const field = $("login-password");
	try {
		await post("/login", { name: $("login-name").value, password: field.value });
		field.value = "";
		const account = await get("/account");
		loginFall.show(0, false);
		enter(account);
	} catch (problem) {
		$("login-problem").textContent = problem.message;
		field.select();
	}
});

onSignedOut(() => {
	if (!$("app").hidden || $("login").hidden)
		showLogin();
});

function enter({ role }) {
	isAdmin = role === "admin";
	$("connection").hidden = !isAdmin;
	// Someone else may have been signed in on this page before.
	view = "";
	$("login").hidden = true;
	$("app").hidden = false;
	let closedSince = null;
	events?.stop();
	events = follow({
		snapshot(all) {
			bots = new Map(all.map(one => [one.id, one]));
			if (!bots.has(shown))
				choose(all[0]?.id ?? null);
			heardAt = performance.now();
			loadHistory();
			render();
		},
		bot: change => update(change, ({ nickname, connection }) => ({ nickname, connection })),
		playlist: change => update(change, ({ queue, played }) => ({ queue, played })),
		player: change => update(change, ({ player }) => ({ player })),
		position: change => update(change, ({ position }, old) => ({ player: { ...old.player, position } })),
		settings: change => update(change, () => ({})),
		deleted({ botId }) {
			bots.delete(botId);
			if (shown === botId)
				choose(bots.keys().next().value ?? null);
			render();
		},
		notification(notice) {
			if (!notice.botId || notice.botId === shown)
				say(notice.text, true);
		},
	}, isOpen => {
		closedSince = isOpen ? null : closedSince ?? performance.now();
		setTimeout(() => {
			const lost = closedSince !== null && performance.now() - closedSince >= 2900;
			$("app").classList.toggle("lost", lost);
			renderNotices();
		}, isOpen ? 0 : 3000);
	});
	loadStatus();
}

function choose(id) {
	shown = id;
	found = null;
	history = [];
	if (id)
		localStorage.setItem("bot", id);
}

/** Takes a change into what is known of a bot, unless something newer is known already. */
function update(change, parts) {
	const old = bots.get(change.botId);
	if (!old) {
		// A new bot: only a snapshot tells all of it.
		events.restart();
		return;
	}
	if (change.version < old.version)
		return;
	const next = { ...old, version: change.version, ...parts(change, old) };
	bots.set(change.botId, next);
	if (change.botId !== shown)
		return;
	if (next.player !== old.player)
		heardAt = performance.now();
	if (next.player.current?.id !== old.player.current?.id || (next.player.state === "playing" && old.player.state === "starting"))
		loadHistory();
	render();
}

async function loadStatus() {
	status = await get("/server/status").catch(() => status);
	renderNotices();
	const isChecking = Object.values(status?.tools ?? {}).some(tool => tool.state === "checking");
	if (isChecking)
		setTimeout(loadStatus, 2000);
}

async function loadHistory() {
	if (!shown)
		return;
	const of = shown;
	const loaded = await get(path("/history")).catch(() => null);
	if (loaded && of === shown) {
		history = loaded;
		if (view === "playlist")
			renderHistory();
	}
}

// What plays now

/** The position now, as far as it can be told between two messages of the server. */
function position() {
	const { player } = bot();
	const told = seconds(player.position) ?? 0;
	const length = seconds(player.current?.duration);
	const since = player.state === "playing" ? (performance.now() - heardAt) / 1000 : 0;
	return Math.min(told + Math.min(since, 15), length ?? Infinity);
}

/** Where the user drags the seek bar to; `null` while they do not. */
let seekTo = null;

function renderPosition() {
	const now = bot();
	const current = now?.player.current;
	const length = seconds(current?.duration);
	const at = current ? seekTo ?? position() : 0;
	// Without a known length, as of a live stream, it simply falls all the way.
	const fraction = !current ? 0 : length ? Math.min(1, at / length) : 1;
	const seek = $("seek");
	fall.show(fraction, now?.player.state === "playing" && seekTo === null);
	seek.style.setProperty("--at", `${fraction * 100}%`);
	seek.setAttribute("aria-valuemax", Math.round(length ?? 0));
	seek.setAttribute("aria-valuenow", Math.round(at));
	seek.setAttribute("aria-valuetext", !current ? "Nothing is playing" : length ? `${clock(at)} of ${clock(length)}` : clock(at));
	seek.setAttribute("aria-disabled", length === null);
	$("elapsed").textContent = current ? clock(at) : "";
	$("length").textContent = length === null ? "" : clock(length);
}

setInterval(() => {
	if (!$("app").hidden && bot()?.player.state === "playing")
		renderPosition();
}, 250);

const sayState = {
	stopped: () => "Not connected",
	connecting: () => "Connecting…",
	connected: ({ channelProblem }) => channelProblem ? `Connected, but not in its channel: ${channelProblem}` : "Connected",
	backoff: ({ reason }) => `${reason ?? "The connection was lost."} It tries again by itself.`,
	failed: ({ reason }) => reason ?? "It could not connect.",
};

function renderNow() {
	const now = bot();
	const { player, connection } = now;
	const current = player.current;
	const isOn = connection.state === "connected" || connection.state === "connecting" || connection.state === "backoff";

	if (bots.size > 1) {
		const choice = h("select", {
			"aria-label": "Bot", onchange: event => { choose(event.target.value); heardAt = performance.now(); loadHistory(); render(true); },
		}, [...bots.values()].map(one => h("option", { value: one.id, selected: one.id === shown }, one.nickname)));
		if ($("bot-name").dataset.shows !== [...bots.values()].map(one => one.id + one.nickname).join() + shown)
			$("bot-name").replaceChildren(choice);
		$("bot-name").dataset.shows = [...bots.values()].map(one => one.id + one.nickname).join() + shown;
	} else {
		$("bot-name").textContent = now.nickname;
		delete $("bot-name").dataset.shows;
	}
	$("bot-state").textContent = sayState[connection.state](connection);
	$("bot-state").className = connection.state;
	$("connection").textContent = isOn ? "Disconnect" : "Connect";

	$("title").textContent = current ? current.title ?? current.link : "Nothing is playing";
	// Long titles stay whole, in smaller letters.
	$("title").dataset.size = $("title").textContent.length > 70 ? "small" : $("title").textContent.length > 32 ? "medium" : "large";
	$("requester").textContent = current
		? `${player.state === "paused" ? "Paused. Requested" : player.state === "starting" ? "Starting. Requested" : "Requested"} by ${current.requestedBy}`
		: now.queue.length > 0 ? "Press play to start the playlist."
			: "Add something to the playlist, here or with !play in the TeamSpeak chat.";
	const plays = player.state === "playing" || player.state === "starting";
	const toggle = $("toggle");
	toggle.setAttribute("aria-label", plays ? "Pause" : "Play");
	toggle.querySelector("use").setAttribute("href", plays ? "#i-pause" : "#i-play");
	toggle.disabled = !current && now.queue.length === 0 && now.played.length === 0;
	$("previous").disabled = now.played.length === 0;
	$("next").disabled = !current && now.queue.length === 0;
	$("stop").disabled = !current;
	if (!$("volume").matches(":active")) {
		$("volume").value = player.volume;
		$("volume-value").textContent = player.volume;
	}
	$("repeat").value = player.repeat;
	document.title = current && plays ? current.title ?? "Fossegrim" : `${now.nickname} on Fossegrim`;
	renderPosition();
}

$("connection").addEventListener("click", () =>
	attempt(() => post(path($("connection").textContent === "Connect" ? "/connect" : "/disconnect"))));
$("toggle").addEventListener("click", () =>
	attempt(() => post(path(["playing", "starting"].includes(bot().player.state) ? "/player/pause" : "/player/play"))));
$("previous").addEventListener("click", () => attempt(() => post(path("/player/previous"))));
$("next").addEventListener("click", () =>
	attempt(() => post(path("/player/skip"), { currentItemId: bot().player.current?.id ?? null })));
$("stop").addEventListener("click", () => attempt(() => post(path("/player/stop"))));
$("repeat").addEventListener("change", event => attempt(() => put(path("/player/repeat"), { mode: event.target.value })));

let volumeSending = null;
$("volume").addEventListener("input", () => {
	$("volume-value").textContent = $("volume").value;
	volumeSending ??= setTimeout(() => {
		volumeSending = null;
		attempt(() => put(path("/player/volume"), { volume: Number($("volume").value) }));
	}, 120);
});

{
	const seek = $("seek");
	const length = () => seconds(bot()?.player.current?.duration);
	const at = event => {
		const area = seek.getBoundingClientRect();
		return Math.max(0, Math.min(1, (event.clientY - area.top) / area.height)) * length();
	};
	const go = to => {
		const current = bot().player.current;
		seekTo = Math.max(0, Math.min(length(), to));
		renderPosition();
		attempt(() => put(path("/player/position"), { currentItemId: current.id, position: span(seekTo) }))
			.finally(() => { seekTo = null; renderPosition(); });
	};
	// Dragging to the side pulls a string. Dragging up or down goes through the track, and so does a click.
	let pressed = null;
	let dragging = false;
	seek.addEventListener("pointerdown", event => {
		if (event.button !== 0 || !event.isPrimary || length() === null)
			return;
		seek.setPointerCapture(event.pointerId);
		pressed = { x: event.clientX, y: event.clientY };
	});
	seek.addEventListener("pointermove", event => {
		if (!event.isPrimary)
			return;
		if (pressed) {
			const aside = Math.abs(event.clientX - pressed.x);
			const along = Math.abs(event.clientY - pressed.y);
			if (Math.max(aside, along) <= 4)
				return;
			pressed = null;
			dragging = along >= aside || !fall.playable;
			if (dragging)
				fall.drop();
		}
		if (dragging) {
			seekTo = at(event);
			renderPosition();
		}
	});
	seek.addEventListener("pointerup", event => {
		if (!event.isPrimary)
			return;
		if (pressed || dragging)
			go(at(event));
		pressed = null;
		dragging = false;
	});
	seek.addEventListener("pointercancel", () => {
		pressed = null;
		if (dragging)
			seekTo = null;
		dragging = false;
		renderPosition();
	});
	seek.addEventListener("keydown", event => {
		const steps = { ArrowDown: 5, ArrowRight: 5, ArrowUp: -5, ArrowLeft: -5, PageDown: 30, PageUp: -30, Home: -Infinity, End: Infinity };
		if (!(event.key in steps) || length() === null)
			return;
		event.preventDefault();
		go(event.key === "End" ? length() - 1 : position() + steps[event.key]);
	});
}

// The views beside it

function render(all = false) {
	const hasBot = !!bot();
	$("app").classList.toggle("empty", !hasBot);
	if (hasBot)
		renderNow();
	const wanted = hasBot ? location.hash.slice(1) || "playlist" : "setup";
	if (wanted !== view || all)
		showView(wanted);
	else if (view === "playlist" && bot().queue !== listed && !held && !dragged)
		renderPlaylist();
}

function showView(name) {
	view = name;
	dragged = null;
	held = false;
	for (const link of document.querySelectorAll("nav a"))
		link.toggleAttribute("aria-current", link.hash === `#${name}`);
	const added = id => {
		choose(id);
		location.hash = "";
		events.restart();
	};
	const views = {
		playlist: playlistView,
		commands: commandsView,
		settings: () => isAdmin
			? settingsView(bot(), status, { added, statusChanged: loadStatus, signedOut: showLogin })
			: operatorView(status, showLogin),
		setup: () => isAdmin ? setupView(added)
			: h("div", {}, h("p", { class: "none" }, "There is no bot yet. Only the admin can add one."), operatorView(status, showLogin)),
	};
	$("view").replaceChildren((views[name] ?? playlistView)());
	if (name === "playlist" || !views[name]) {
		view = "playlist";
		renderFound();
		renderPlaylist();
		renderHistory();
	}
}

addEventListener("hashchange", () => {
	if (!$("app").hidden)
		render();
});

/** What keeps the bot from playing, and what to do about it. */
function renderNotices() {
	const notices = [];
	const tools = status?.tools;
	const again = isAdmin && h("button", {
		onclick: () => attempt(async () => { await post("/server/tool-checks"); await loadStatus(); }),
	}, "Check again");
	if ($("app").classList.contains("lost"))
		notices.push(h("p", { class: "notice" }, "The server does not answer. This page tries again by itself."));
	else if (tools?.ffmpeg.state === "missing")
		notices.push(h("p", { class: "notice" }, "ffmpeg is missing on the server, so nothing can play. Install it, for example with “apt install ffmpeg”. ", again));
	else if (tools?.ytDlp.state === "missing")
		notices.push(h("p", { class: "notice" }, "yt-dlp is missing on the server, so nothing can be found. ", again));
	else if (tools?.ytDlp.state === "tooOld")
		notices.push(h("p", { class: "notice" }, "yt-dlp is too old for YouTube. Update it, or let Fossegrim do that in the settings. ", again));
	else if (tools?.deno.state === "missing" || tools?.deno.state === "tooOld")
		notices.push(h("p", { class: "notice" }, "Deno is missing on the server or too old. Without it, many videos do not play. ", again));
	$("notices").replaceChildren(...notices);
}

const isLink = text => /^https?:\/\//i.test(text.trim());

function playlistView() {
	const query = h("input", {
		id: "query", type: "text", autocomplete: "off", spellcheck: "false", "aria-label": "YouTube link or search",
		placeholder: "YouTube link, or words to search for",
		oninput: () => { submit.textContent = query.value.trim() && !isLink(query.value) ? "Search" : "Add to playlist"; },
	});
	const submit = h("button", { class: "primary" }, "Add to playlist");
	const add = placement => attempt(async () => {
		if (!query.value.trim()) {
			query.focus();
			return;
		}
		await enqueue(query.value, placement);
		query.value = "";
		query.dispatchEvent(new Event("input"));
		found = null;
		renderFound();
	});
	return h("div", {},
		h("form", {
			class: "add",
			onsubmit: event => {
				event.preventDefault();
				if (!query.value.trim() || isLink(query.value))
					add("last");
				else
					search(query.value.trim(), submit);
			},
		}, query, h("div", { class: "actions" }, submit,
			h("button", { type: "button", onclick: () => add("now") }, "Play now"),
			h("button", { type: "button", onclick: () => add("next") }, "Play next"))),
		h("section", { id: "found", "aria-label": "Found", hidden: true }),
		h("section", { id: "queue", "aria-label": "Playlist", onpointerdown: () => { held = true; } }),
		h("section", { id: "history", "aria-label": "Played before" }));
}

const enqueue = (query, placement) => post(path("/queue"), { query: query.trim(), placement });

async function search(term, button) {
	button.disabled = true;
	button.textContent = "Searching…";
	const tracks = await attempt(() => get(path(`/search?term=${encodeURIComponent(term)}`)));
	button.disabled = false;
	button.textContent = "Search";
	if (tracks) {
		found = { term, tracks };
		renderFound();
	}
}

function renderFound() {
	const section = $("found");
	// Another view may have been opened while the server searched.
	if (!section)
		return;
	section.hidden = !found;
	if (!found)
		return;
	const close = () => { found = null; renderFound(); $("query").focus(); };
	section.replaceChildren(
		h("header", {}, h("h2", {}, `Found for “${found.term}”`), h("button", { class: "quiet", onclick: close }, "Close")),
		found.tracks.length === 0 ? h("p", { class: "none" }, "Nothing. Try other words.") : h("ol", { class: "tracks" }, found.tracks.map(track =>
			h("li", {},
				h("div", { class: "what" }, link(track.link, track.title)),
				time(track.duration),
				h("div", { class: "row-actions" },
					...[["last", "Add"], ["now", "Play now"], ["next", "Play next"]].map(([placement, label]) => h("button", {
						class: "small",
						onclick: () => attempt(async () => { await enqueue(track.link, placement); say(`${track.title} is in the playlist.`); }),
					}, label)))))));
}

const link = (to, text) => h("a", { href: to, target: "_blank", rel: "noreferrer", class: "title" }, text);
const time = duration => h("span", { class: "time" }, seconds(duration) === null ? "" : clock(seconds(duration)));

/** The ID of the item that is dragged. */
let dragged = null;

/**
 * The queue as the page shows it. The list is made anew only when that has changed, and not while something in it is held
 * down: a button that is gone before it is let go was never clicked.
 */
let listed = null;
let held = false;

// The release after a right click goes to the menu of the browser, not to the page.
for (const end of ["pointerup", "pointercancel", "contextmenu", "blur"])
	addEventListener(end, () => {
		if (!held)
			return;
		held = false;
		// After the click.
		setTimeout(() => $("app").hidden || render());
	});

function renderPlaylist() {
	const { queue } = bot();
	listed = queue;
	const section = $("queue");
	const focused = document.activeElement?.dataset?.focus;
	const total = queue.reduce((sum, item) => sum + (seconds(item.duration) ?? 0), 0);
	const move = (item, to) => attempt(() => put(path(`/queue/${item.id}/position`), { position: to }));

	section.replaceChildren(
		h("header", {},
			h("h2", {}, "Up next"),
			queue.length > 0 && h("p", {}, `${queue.length === 1 ? "1 track" : `${queue.length} tracks`}${total > 0 ? `, ${clock(total)}` : ""}`),
			queue.length > 1 && h("button", { class: "quiet", "data-focus": "shuffle", onclick: () => attempt(() => post(path("/queue/shuffle"))) }, "Shuffle"),
			queue.length > 0 && h("button", { class: "quiet", "data-focus": "clear", onclick: () => attempt(() => remove(path("/queue"))) }, "Clear")),
		queue.length === 0
			? h("p", { class: "none" }, "Nothing comes next. Add a link above, or write !add and the link in the TeamSpeak chat.")
			: h("ol", { class: "tracks queue" }, queue.map((item, index) => {
				const name = item.title ?? item.link;
				const ready = item.state === "ready";
				const row = h("li", {
					draggable: "true", class: ready ? "" : "resolving",
					ondragstart: event => {
						dragged = item.id;
						event.dataTransfer.effectAllowed = "move";
						event.dataTransfer.setData("text/plain", item.link);
						row.classList.add("dragged");
					},
					ondragend: () => { dragged = null; renderPlaylist(); },
					ondragover: event => {
						if (!dragged)
							return;
						event.preventDefault();
						const from = bot().queue.findIndex(other => other.id === dragged);
						row.classList.toggle("drop-before", index < from);
						row.classList.toggle("drop-after", index > from);
					},
					ondragleave: () => row.classList.remove("drop-before", "drop-after"),
					ondrop: event => {
						event.preventDefault();
						const moved = bot().queue.find(other => other.id === dragged);
						if (moved && moved.id !== item.id)
							move(moved, index);
					},
				},
				h("button", {
					class: "number", "aria-label": `Play ${name} now`, title: "Play now", "data-focus": `play-${item.id}`,
					onclick: () => attempt(() => post(path(`/queue/${item.id}/play`))),
				}, h("span", {}, String(index + 1)), icon("play")),
				h("div", { class: "what" },
					ready ? link(item.link, name) : h("span", { class: "title" }, name),
					h("span", { class: "who" }, ready ? item.requestedBy : `Looking for it, requested by ${item.requestedBy}`)),
				time(item.duration),
				h("div", { class: "row-actions" },
					action("up", `Move ${name} up`, `up-${item.id}`, () => move(item, index - 1), index === 0),
					action("down", `Move ${name} down`, `down-${item.id}`, () => move(item, index + 1), index === queue.length - 1),
					action("remove", `Remove ${name}`, `remove-${item.id}`, () => attempt(() => remove(path(`/queue/${item.id}`))))));
				return row;
			})));
	// The list is made anew with every change; whoever uses the keyboard stays where they were.
	if (focused)
		section.querySelector(`[data-focus="${focused}"]:not(:disabled)`)?.focus();
}

const action = (name, label, focus, onclick, disabled = false) =>
	h("button", { class: "icon", "aria-label": label, title: label.split(" ")[0] + (name === "up" ? " up" : name === "down" ? " down" : ""), "data-focus": focus, disabled, onclick }, icon(name));

function renderHistory() {
	const section = $("history");
	// What plays right now is already in it.
	const current = bot().player.current;
	const all = current && history[0]?.link === current.link ? history.slice(1) : history;
	section.hidden = all.length === 0;
	const day = new Date().toDateString();
	const when = at => new Date(at).toDateString() === day
		? new Date(at).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", hourCycle: "h23" })
		: new Date(at).toLocaleDateString([], { day: "numeric", month: "short" });
	section.replaceChildren(
		h("header", {}, h("h2", {}, "Played before")),
		h("ol", { class: "tracks" }, all.slice(0, wholeHistory ? all.length : 8).map(entry => h("li", {},
			h("span", { class: "when" }, when(entry.playedAt)),
			h("div", { class: "what" }, link(entry.link, entry.title), h("span", { class: "who" }, entry.requestedBy)),
			h("div", { class: "row-actions" },
				h("button", { class: "small", onclick: () => attempt(() => enqueue(entry.link, "last")) }, "Add again"))))),
		!wholeHistory && all.length > 8
			? h("button", { class: "quiet", onclick: () => { wholeHistory = true; renderHistory(); } }, `Show all ${all.length}`) : "");
}

start();
