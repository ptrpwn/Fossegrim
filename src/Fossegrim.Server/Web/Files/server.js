// Talks to the server: requests, and the events it sends while the page is open.

/** A request the server refused. The message says why, in words for the user. */
export class Refused extends Error {
	constructor(status, message) {
		super(message);
		this.status = status;
	}
}

let signedOut = () => {};

/** Called when the server no longer knows the login. */
export function onSignedOut(callback) {
	signedOut = callback;
}

export async function request(method, path, body) {
	let response;
	try {
		response = await fetch(`/api/v1${path}`, {
			method,
			// Only these pages send it, so that no other page can give orders in the name of the user.
			headers: { "X-Fossegrim": "1", ...(body === undefined ? {} : { "Content-Type": "application/json" }) },
			body: body === undefined ? undefined : JSON.stringify(body),
		});
	} catch {
		throw new Refused(0, "The server does not answer. Is it running?");
	}
	if (response.status === 401) {
		signedOut();
		throw new Refused(401, "Sign in first.");
	}
	const text = await response.text();
	const content = text && /json/.test(response.headers.get("Content-Type") ?? "") ? JSON.parse(text) : null;
	if (!response.ok)
		throw new Refused(response.status, content?.detail ?? content?.title ?? `The server answered ${response.status}.`);
	return content;
}

export const get = path => request("GET", path);
export const post = (path, body) => request("POST", path, body);
export const put = (path, body) => request("PUT", path, body);
export const remove = path => request("DELETE", path);

/**
 * Follows the events until stopped. The first one after each connection is a snapshot of everything.
 * @param {Record<string, (content: any) => void>} handlers by the name of the event
 * @param {(isOpen: boolean) => void} changed whether events arrive
 */
export function follow(handlers, changed) {
	let source = null;
	let retry = 0;
	// Grows whenever the events are no longer wanted, so that a try that is under way then does not open them again.
	let closed = 0;

	function open() {
		source = new EventSource("/api/v1/events");
		for (const [name, handle] of Object.entries(handlers))
			source.addEventListener(name, event => handle(JSON.parse(event.data)));
		source.onopen = () => changed(true);
		source.onerror = () => {
			changed(false);
			if (source.readyState !== EventSource.CLOSED)
				return;
			// Refused: either the login has ended, which this request finds out, or the server is not up yet.
			const before = closed;
			retry = setTimeout(() => get("/bots").then(
				() => closed === before && open(),
				problem => { if (closed === before && problem.status !== 401) retry = setTimeout(open, 3000); }), 1000);
		};
	}

	function close() {
		closed++;
		clearTimeout(retry);
		source?.close();
		source = null;
	}

	// A hidden page needs no events, and browsers open only a few connections to one server at a time.
	const visibility = () => {
		close();
		if (!document.hidden)
			open();
	};
	document.addEventListener("visibilitychange", visibility);
	visibility();
	return {
		restart: visibility,
		stop() {
			document.removeEventListener("visibilitychange", visibility);
			close();
		},
	};
}
