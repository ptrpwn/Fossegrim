// Small helpers to build the page.

export const $ = id => document.getElementById(id);

/**
 * An element with attributes and children. Names that begin with "on" are listeners; `true` sets an attribute without a
 * value; `null`, `undefined` and `false` leave it out. Text is never read as HTML.
 */
export function h(tag, attributes = {}, ...children) {
	const element = document.createElement(tag);
	for (const [name, value] of Object.entries(attributes)) {
		if (name.startsWith("on"))
			element.addEventListener(name.slice(2), value);
		else if (value !== null && value !== undefined && value !== false)
			element.setAttribute(name, value === true ? "" : value);
	}
	element.append(...children.flat().filter(child => child !== null && child !== undefined && child !== false));
	return element;
}

export function icon(name) {
	const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
	const use = document.createElementNS("http://www.w3.org/2000/svg", "use");
	use.setAttribute("href", `#i-${name}`);
	svg.setAttribute("aria-hidden", "true");
	svg.append(use);
	return svg;
}

/** Seconds of a time span of the server, such as "00:03:33.5" or "1.02:03:04"; `null` for none. */
export function seconds(span) {
	const match = /^(?:(\d+)\.)?(\d+):(\d+):(\d+(?:\.\d+)?)$/.exec(span ?? "");
	return match ? Number(match[1] ?? 0) * 86400 + Number(match[2]) * 3600 + Number(match[3]) * 60 + Number(match[4]) : null;
}

/** A time span for the server. */
export function span(total) {
	const pad = number => String(number).padStart(2, "0");
	const whole = Math.floor(total);
	return `${pad(Math.floor(whole / 3600))}:${pad(Math.floor(whole / 60) % 60)}:${pad(whole % 60)}`;
}

/** 3:33, or 1:02:03 from an hour on. */
export function clock(total) {
	const whole = Math.floor(total);
	const pad = number => String(number).padStart(2, "0");
	return whole >= 3600
		? `${Math.floor(whole / 3600)}:${pad(Math.floor(whole / 60) % 60)}:${pad(whole % 60)}`
		: `${Math.floor(whole / 60)}:${pad(whole % 60)}`;
}

/** Says something at the edge of the page for a while. */
export function say(text, isProblem = false) {
	const toast = h("p", { class: isProblem ? "toast problem" : "toast" }, text);
	$("toasts").append(toast);
	setTimeout(() => toast.remove(), isProblem ? 9000 : 4000);
}

/** Runs what a click asked for and says why when it did not work. */
export async function attempt(action) {
	try {
		return await action();
	} catch (problem) {
		if (problem.status !== 401)
			say(problem.message, true);
		return undefined;
	}
}
