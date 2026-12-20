// The views that are opened now and then: the settings, the chat commands, and setting up the first bot.

import { get, post, put, remove } from "/server.js";
import { attempt, h, say } from "/page.js";

const field = (label, input, help) => h("label", { class: "field" }, h("span", {}, label), input, help && h("small", {}, help));
const check = (label, input, help) => h("label", { class: "check" }, input, h("span", {}, label, help && h("small", {}, help)));
const text = (name, value, more = {}) => h("input", { name, type: "text", value: value ?? "", autocomplete: "off", ...more });
const tick = (name, checked) => h("input", { name, type: "checkbox", checked });
const choice = (name, value, options) =>
	h("select", { name }, Object.entries(options).map(([key, label]) => h("option", { value: key, selected: key === value }, label)));

/** A form that sends itself and says so. */
function form(attributes, send, ...children) {
	return h("form", {
		...attributes,
		onsubmit: async event => {
			event.preventDefault();
			const button = event.submitter;
			if (button)
				button.disabled = true;
			await attempt(() => send(event.target.elements, event.target));
			if (button)
				button.disabled = false;
		},
	}, ...children);
}

/** A password that is already set is never sent to the page. An empty field keeps it. */
function secret(name, label, isSet, help) {
	const input = h("input", {
		name, type: "password", autocomplete: "new-password", placeholder: isSet ? "Set. Leave empty to keep it." : "",
	});
	if (!isSet)
		return field(label, input, help);
	return h("div", {}, field(label, input, help), check("Remove this password", tick(`${name}-clear`, false)));
}

/** What to send for a password: `null` keeps it, an empty one removes it. */
const secretOf = (fields, name) => fields[`${name}-clear`]?.checked ? "" : fields[name].value || null;

const server = settings => field("TeamSpeak server", text("serverAddress", settings?.serverAddress, { required: true, placeholder: "ts.example.net" }),
	`Add the port if it is not 9987, as in ts.example.net:9988.${settings ? " A new address forgets the passwords." : ""}`);
const nickname = settings => field("Nickname of the bot", text("nickname", settings?.nickname ?? "Music", { required: true, minlength: 3, maxlength: 30 }));
const channel = settings => field("Channel", text("channel", settings?.channel, { placeholder: "Lobby/Music" }),
	"Its path with slashes, or its number as in /122. Empty for the channel where everyone arrives.");

const settingsOf = fields => ({
	serverAddress: fields.serverAddress.value,
	nickname: fields.nickname.value,
	channel: fields.channel.value.trim() || null,
	serverPassword: secretOf(fields, "serverPassword"),
	channelPassword: secretOf(fields, "channelPassword"),
});

/** @param {(id: string) => void} added */
export function setupView(added) {
	return form({ class: "setup" }, async fields => {
		const bot = await post("/bots", { ...settingsOf(fields), connectOnStart: true });
		added(bot.id);
		await post(`/bots/${bot.id}/connect`);
	},
	h("h1", {}, "Where should the bot play?"),
	h("p", {}, "It joins your TeamSpeak server like any other user. Afterwards, everyone there can write !help to it."),
	server(), nickname(), channel(),
	secret("serverPassword", "Password of the server", false, "Only if it has one."),
	secret("channelPassword", "Password of the channel", false, "Only if it has one."),
	h("button", { class: "primary" }, "Add bot and connect"));
}

export function settingsView(bot, status, { added, statusChanged, signedOut }) {
	const view = h("div", { class: "settings" }, h("p", { class: "none" }, "Loading…"));
	attempt(async () => {
		const [own, roles, general, account, operator] = await Promise.all([
			get(`/bots/${bot.id}/settings`), get(`/bots/${bot.id}/roles`), get("/server/settings"), get("/account"), get("/operator"),
		]);
		view.replaceChildren(
			botSection(bot, own, added), chatSection(bot, roles), generalSection(general),
			toolsSection(general.ytDlp, status, statusChanged), accountSection(account, signedOut), operatorSection(operator), aboutSection(status));
	});
	return view;
}

/** What an operator sees in place of the settings. */
export function operatorView(status, signedOut) {
	return h("div", { class: "settings" },
		h("section", {},
			h("h2", {}, "Signed in as operator"),
			form({}, async () => { await post("/logout"); signedOut(); },
				h("p", {}, "You control the music. Only the admin can connect the bot and change its settings."),
				h("button", {}, "Sign out"))),
		aboutSection(status));
}

const signOutButton = signedOut =>
	h("button", { type: "button", onclick: () => attempt(async () => { await post("/logout"); signedOut(); }) }, "Sign out");

function botSection(bot, own, added) {
	const path = `/bots/${bot.id}`;
	return h("section", {},
		h("h2", {}, "Bot"),
		form({}, async (fields, target) => {
			const changed = await put(`${path}/settings`, { ...settingsOf(fields), connectOnStart: fields.connectOnStart.checked });
			say("Saved. A connected bot connects again when the server or its name has changed.");
			target.closest("section").replaceWith(botSection(bot, changed, added));
		},
		server(own), nickname(own), channel(own),
		secret("serverPassword", "Password of the server", own.serverPassword === "set"),
		secret("channelPassword", "Password of the channel", own.channelPassword === "set"),
		check("Connect again after the server was restarted", tick("connectOnStart", own.connectOnStart)),
		h("button", { class: "primary" }, "Save bot")),
		h("details", {}, h("summary", {}, "Use another TeamSpeak identity"),
			form({}, async (fields, target) => {
				await put(`${path}/identity`, { identity: fields.identity.value.trim() });
				target.reset();
				say("The bot uses the new identity from its next connection on.");
			},
			h("p", {}, "The bot made one for itself. Import one to keep the rights that another bot has on the server. It cannot be shown again later."),
			field("Exported identity", h("textarea", { name: "identity", rows: 3, required: true, autocomplete: "off", spellcheck: "false" })),
			h("button", {}, "Import identity"))),
		h("details", {}, h("summary", {}, "Add another bot"), setupForm(added)),
		h("details", {}, h("summary", {}, "Delete this bot"),
			h("p", {}, `${bot.nickname} leaves the server. Its settings, identity, playlist and history are deleted for good.`),
			h("button", { class: "danger", onclick: () => attempt(() => remove(path)) }, `Delete ${bot.nickname}`)));
}

function setupForm(added) {
	const setup = setupView(added);
	setup.classList.remove("setup");
	setup.querySelector("h1").remove();
	setup.querySelector("p").remove();
	return setup;
}

function chatSection(bot, roles) {
	const groups = new Set(roles.djGroups ?? []);
	const users = new Set(roles.djUsers ?? []);
	const list = (name, chosen, known, unknown) => {
		const all = [...known, ...[...chosen].filter(id => !known.some(one => one.id === id)).map(id => ({ id, name: `${unknown} ${id}` }))];
		return all.map(({ id, name: label }) => check(label, h("input", {
			type: "checkbox", name, value: id, checked: chosen.has(id),
			onchange: event => event.target.checked ? chosen.add(id) : chosen.delete(id),
		})));
	};
	const groupList = h("div", { class: "checks" });
	const userList = h("div", { class: "checks" });
	const show = (serverGroups, online) => {
		groupList.replaceChildren(...list("djGroups", groups, serverGroups.map(({ id, name }) => ({ id, name })), "Group"));
		userList.replaceChildren(...list("djUsers", users, online.map(({ uniqueId, nickname: name }) => ({ id: uniqueId, name })), "User"));
		for (const [target, none] of [[groupList, "The bot sees the groups once it is connected."], [userList, "The bot sees who is there once it is connected."]])
			if (!target.hasChildNodes())
				target.append(h("p", { class: "none" }, none));
	};
	show([], []);
	Promise.all([get(`/bots/${bot.id}/server-groups`), get(`/bots/${bot.id}/online-users`)]).then(([found, online]) => show(found, online), () => {});

	const selected = h("fieldset", { hidden: roles.mode !== "selected" },
		h("legend", {}, "DJs"),
		h("p", {}, "DJs may do everything in chat. All others may add to the playlist, and remove what they added."),
		h("h3", {}, "Server groups"), groupList, h("h3", {}, "Users"), userList,
		check("Others may add to the playlist", tick("listenersMayPlay", roles.listenersMayPlay)));
	const mode = choice("mode", roles.mode, { everyone: "Everyone", selected: "Chosen DJs", nobody: "Nobody, only this page" });
	mode.addEventListener("change", () => { selected.hidden = mode.value !== "selected"; });
	return h("section", {},
		h("h2", {}, "Control in the TeamSpeak chat"),
		form({}, async fields => {
			await put(`/bots/${bot.id}/roles`, {
				mode: fields.mode.value, djGroups: [...groups], djUsers: [...users],
				channelOnly: fields.channelOnly.checked, listenersMayPlay: fields.listenersMayPlay.checked,
			});
			say("Saved. It counts from the next command on.");
		},
		field("Who may control the bot", mode), selected,
		check("Only from the channel of the bot", tick("channelOnly", roles.channelOnly), "Otherwise also by private message from anywhere on the server. !come always works from anywhere."),
		h("button", { class: "primary" }, "Save chat control")));
}

function generalSection(general) {
	return h("section", {},
		h("h2", {}, "All bots"),
		form({}, async fields => {
			await put("/server/settings", {
				language: { code: fields.language.value },
				nowPlayingMessage: { enabled: fields.nowPlaying.checked },
				playlists: { limit: Number(fields.limit.value) },
				logging: { level: fields.level.value },
			});
			say("Saved.");
		},
		field("Language in the chat", choice("language", general.language.code, { en: "English", de: "Deutsch" })),
		check("Write each new track into the channel", tick("nowPlaying", general.nowPlayingMessage.enabled),
			"Otherwise the bots only write when they are asked something, when a search found a track, or when something did not work."),
		field("Tracks from one YouTube playlist at most", h("input", { name: "limit", type: "number", min: 1, max: 1000, value: general.playlists.limit, required: true })),
		field("Log", choice("level", general.logging.level, {
			error: "Errors", warning: "Warnings", information: "Normal", debug: "Detailed", trace: "Everything",
		}), "In the journal, and in the folder logs of the data directory."),
		h("button", { class: "primary" }, "Save")));
}

const toolStates = { checking: () => "Checking…", found: tool => tool.version ?? "Found", missing: () => "Missing", tooOld: tool => `${tool.version ?? "Found"}, too old` };

function toolsSection(ytDlp, status, statusChanged) {
	const tools = status?.tools;
	const table = h("dl", {}, tools && [["yt-dlp", tools.ytDlp], ["ffmpeg", tools.ffmpeg], ["Deno", tools.deno]].map(([name, tool]) =>
		h("div", {}, h("dt", {}, name), h("dd", { class: tool.state }, toolStates[tool.state](tool)))));
	const path = field("Path of yt-dlp", text("path", ytDlp.path, { placeholder: "From the search path" }));
	const updates = check("Keep it up to date", tick("updates", ytDlp.updates));
	const source = choice("source", ytDlp.source, { managed: "Fossegrim downloads it", system: "The one installed on the server" });
	const follow = () => { path.hidden = source.value === "managed"; updates.hidden = source.value !== "managed"; };
	source.addEventListener("change", follow);
	follow();
	return h("section", {},
		h("h2", {}, "Programs on the server"),
		table,
		form({}, async fields => {
			await put("/server/settings", {
				ytDlp: {
					source: fields.source.value, path: fields.path.value.trim() || null,
					updates: fields.updates.checked, denoPath: fields.denoPath.value.trim() || null,
				},
			});
			await post("/server/tool-checks");
			await statusChanged();
			say("Saved.");
		},
		field("yt-dlp", source, "It finds the audio on YouTube, and has to be updated often."),
		path, updates,
		field("Path of Deno", text("denoPath", ytDlp.denoPath, { placeholder: "From the search path" }), "yt-dlp needs it for many videos."),
		h("button", { class: "primary" }, "Save and check again")));
}

function accountSection(account, signedOut) {
	const name = h("input", {
		name: "name", autocomplete: "username", autocapitalize: "none", spellcheck: "false", maxlength: 64, required: true, value: account.name,
	});
	return h("section", {},
		h("h2", {}, "Signing in to this page"),
		form({}, async fields => {
			await put("/account", {
				currentPassword: fields.current.value, name: fields.name.value, password: fields.password.value || null,
			});
			fields.current.value = fields.password.value = "";
			say("Saved. All other browsers with your account have to sign in again.");
		},
		field("Name", name),
		field("New password", h("input", { name: "password", type: "password", autocomplete: "new-password", minlength: 8 }), "At least 8 characters. Empty keeps the old one."),
		field("Password now", h("input", { name: "current", type: "password", autocomplete: "current-password", required: true })),
		h("div", { class: "actions" }, h("button", { class: "primary" }, "Save"), signOutButton(signedOut))));
}

/** The account for others. Its password is shown while it is typed, to pass it on, and so that no browser keeps it as that of the admin. */
function operatorSection(operator) {
	return h("section", {},
		h("h2", {}, "Operator account"),
		form({}, async (fields, target) => {
			const changed = await put("/operator", { password: fields.password.value });
			target.closest("section").replaceWith(operatorSection(changed));
			say(`Saved. Whoever was signed in as ${changed.name} has to sign in again.`);
		},
		h("p", {}, "For others who may control the music on this page, but not see or change any settings. ",
			operator.passwordSet ? `They sign in with the name ${operator.name} and its password.`
				: `It has no password yet, so nobody can use it. Once it has one, they sign in with the name ${operator.name}.`),
		field(operator.passwordSet ? "New password for the operator" : "Password for the operator",
			h("input", { name: "password", type: "text", autocomplete: "off", autocapitalize: "none", spellcheck: "false", minlength: 8, maxlength: 256, required: true }),
			"At least 8 characters. Write it down to pass it on: it cannot be shown again."),
		h("button", { class: "primary" }, operator.passwordSet ? "Change password" : "Set password")));
}

function aboutSection(status) {
	const out = (to, label) => h("a", { href: to, target: "_blank", rel: "noreferrer" }, label);
	return h("section", {},
		h("h2", {}, "About"),
		h("p", {}, `Fossegrim ${status?.version ?? ""}. This is a changed version of `,
			out("https://github.com/CherryB3rry/Fossegrim", "Fossegrim by CherryB3rry"),
			" with a web interface, under the Open Software License 3.0. ",
			out("https://github.com/ptrpwn/Fossegrim", "Source code of this version"), "."));
}

const commands = [
	["Play", [
		["!play link or words", "Plays it now. The playlist goes on afterwards.", "!p"],
		["!add link or words", "Adds it to the end of the playlist. A link to a YouTube playlist adds all its tracks.", "!a"],
		["!playnext link or words", "Plays it after the current track.", "!insert"],
		["!search words", "Shows what YouTube finds. Then !play 2 or !add 2 takes the second one.", "!find"],
	]],
	["Control", [
		["!next", "Plays the next track of the playlist. !next 3 goes on by three tracks.", "!skip, !n, !fwd"],
		["!ffwd", "Skips to the track after the next one, like !next 2."],
		["!previous", "Goes back to the track before.", "!prev, !back"],
		["!pause and !resume", "Hold the track, and go on.", "!unpause"],
		["!stop", "Ends the music and keeps the playlist. !play goes on."],
		["!seek 1:30", "Goes to a position. !seek +30 and !seek -10 go on or back."],
		["!volume 40", "From 0 to 100. !volume +10 and !volume -10 change it.", "!vol, !v"],
		["!repeat one", "Repeats this track. Also !repeat all and !repeat off.", "!loop"],
	]],
	["Playlist", [
		["!playlist", "What plays and what comes next. !playlist 2 shows the second page.", "!queue, !list"],
		["!np", "What is playing, with its link.", "!song"],
		["!this", "Only artist, title and link of what is playing.", "!current"],
		["!jump 3", "Plays number 3 of the playlist now.", "!goto"],
		["!remove 3", "Takes number 3 out of the playlist.", "!rm, !delete"],
		["!move 5 1", "Makes number 5 the first one.", "!mv"],
		["!shuffle", "Puts the playlist into a random order.", "!mix"],
		["!clear", "Empties the playlist. The current track plays on."],
		["!history", "What played before."],
	]],
	["Bot", [
		["!come", "The bot comes into your channel. Write it to the bot in a private message.", "!join"],
		["!home", "It goes back to its own channel.", "!leave"],
		["!status", "The connection, how long the bot has been running, what is playing, the next three tracks and more."],
		["!help", "All commands in short. !help play tells more about one.", "!commands"],
	]],
];

export function commandsView() {
	return h("div", { class: "commands" },
		h("p", {}, "Write these into the channel of the bot, or to the bot in a private message. When the bot says nothing, it worked."),
		commands.map(([title, list]) => h("section", {}, h("h2", {}, title),
			h("dl", {}, list.map(([name, about, others]) =>
				h("div", {}, h("dt", {}, name), h("dd", {}, about, others && h("small", {}, `Also ${others}`))))))));
}
