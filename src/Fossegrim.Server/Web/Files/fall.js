// The strings in the waterfall. What has played of the track falls along them as rain, down to where the track is. They
// are played like those of a guitar: a string can be pulled and let go, and the pointer plucks softly what it only
// passes. The sound goes through the rain in rings, as short waves from high up and as long ones from far down.

const STRINGS = 6;
/** Water alone needs fewer pictures than a string that swings. */
const FRAME = 1000 / 40;
const OVERTONES = 6;
const CYCLES = 3;
const MOST_WAVES = 12;
const calm = matchMedia("(prefers-reduced-motion: reduce)");

/** A number from 0 to 1 that looks random and is the same for the same `i`. */
const scatter = i => {
	const value = Math.sin(i * 127.1 + 11.7) * 43758.5453;
	return value - Math.floor(value);
};

export class Fall {
	/** The strings are over this element. */
	#area;
	#canvas;
	#context;
	#scale = 1;
	#strings = [];
	#threads = [];
	#streak = null;
	#drops = [];
	#waves = [];
	#width = 0;
	#height = 0;
	/** The picture is wider than the area by this much on both sides, for strings that are pulled out of it. */
	#room = 0;
	/** How far a string is pulled for a tone of full strength. It slips off a pointer that only passes at half of that. */
	#full = 0;
	#furthest = 0;
	#fraction = 0;
	#flowing = false;
	#frame = 0;
	#last = 0;
	#time = 0;
	#pointer = null;
	#touched = false;
	/** The string the user pulls, from pressing to letting go. */
	#grab = null;
	/** Above 1, waves are drawn in longer pieces, and fewer of them, as the browser does not keep up. */
	#coarse = 1;
	/** How long the pieces are. */
	#piece = 6;

	/**
	 * @param {HTMLElement} area what the strings are over, and where they can be pulled
	 * @param {HTMLCanvasElement} canvas
	 */
	constructor(area, canvas) {
		this.#area = area;
		this.#canvas = canvas;
		this.#context = canvas.getContext("2d");
		new ResizeObserver(() => this.#resize()).observe(canvas);
		const place = event => {
			const { left, top } = canvas.getBoundingClientRect();
			return [event.clientX - left, event.clientY - top];
		};
		area.addEventListener("pointerdown", event => {
			if (event.button === 0 && event.isPrimary && this.#take(...place(event)))
				area.setPointerCapture(event.pointerId);
		});
		// Around the area as well, so that a quick stroke from the side meets all strings.
		const around = area.parentElement;
		around.addEventListener("pointermove", event => {
			if (event.isPrimary)
				this.#play(...place(event));
		});
		around.addEventListener("pointerup", event => {
			if (event.isPrimary)
				this.#pluck();
		});
		for (const end of ["pointerleave", "pointercancel"])
			around.addEventListener(end, () => this.#letGo());
		calm.addEventListener("change", () => {
			this.#quiet();
			this.#draw();
			this.#run();
		});
	}

	/**
	 * @param {number} fraction how far the water falls, from 0 to 1
	 * @param {boolean} flowing whether it moves
	 */
	show(fraction, flowing) {
		const changed = Math.abs(fraction - this.#fraction) * this.#height > 0.5 || flowing !== this.#flowing;
		this.#fraction = fraction;
		this.#flowing = flowing;
		if (changed && !this.#frame)
			this.#draw();
		this.#run();
	}

	/** Whether strings can be pulled. They are still for users who want less motion. */
	get playable() {
		return !calm.matches;
	}

	/** Lets go of the string the user pulls, as the pointer turned out to be meant for something else. */
	drop() {
		if (this.#grab === null || this.#grab.string === null)
			return;
		this.#release(this.#grab.string, this.#grab.string.held.pull);
		this.#grab.string = null;
		this.#run();
	}

	#resize() {
		const scale = devicePixelRatio || 1;
		const picture = this.#canvas.getBoundingClientRect();
		const { left, width, height } = this.#area.getBoundingClientRect();
		if (width === 0 || height === 0)
			return;
		this.#room = left - picture.left;
		this.#width = width;
		this.#height = height;
		this.#scale = scale;
		this.#canvas.width = Math.round(picture.width * scale);
		this.#canvas.height = Math.round(height * scale);
		const space = width / STRINGS;
		this.#full = Math.min(30, space * 0.6);
		this.#furthest = Math.min(90, space * 1.7);
		// From the thick low string to the thin high one.
		const thickness = Math.min(1.7, Math.max(1, space / 30));
		this.#strings = Array.from({ length: STRINGS }, (_, i) => ({
			x: this.#room + (i + 0.5) * space, weight: (2.6 - i * 0.34) * thickness, low: 1 - i / (STRINGS - 1), held: null, tones: [], age: 0,
		}));
		this.#waves = [];
		this.#grab = null;
		// Some of the water is broad and slow, most of it fine and fast.
		this.#threads = Array.from({ length: Math.round(width * 0.85) }, (_, i) => {
			const broad = scatter(i + 500) ** 3;
			const length = 70 + scatter(i + 100) * 190;
			return {
				x: this.#room + 2 + scatter(i) * (width - 4), width: 0.7 + broad * 3.6, length,
				gap: length * (1.1 + scatter(i + 200) * 1.3), speed: 330 - broad * 130 + scatter(i + 300) * 160,
				light: 0.75 - broad * 0.4, phase: scatter(i + 400) * 1000,
			};
		});
		this.#streak = this.#paintStreak();
		this.#draw();
	}

	/** As #rrggbb, to which two digits for the opacity can be added. */
	#colors() {
		const style = getComputedStyle(this.#canvas);
		return { water: style.getPropertyValue("--water").trim(), foam: style.getPropertyValue("--foam").trim() };
	}

	/** One streak of water: it fades in from above and ends where it has fallen to. */
	#paintStreak() {
		const streak = document.createElement("canvas");
		streak.width = 1;
		streak.height = 128;
		const context = streak.getContext("2d");
		const { water, foam } = this.#colors();
		const gradient = context.createLinearGradient(0, 0, 0, 128);
		gradient.addColorStop(0, `${water}00`);
		gradient.addColorStop(0.55, water);
		gradient.addColorStop(0.93, foam);
		gradient.addColorStop(1, `${foam}00`);
		context.fillStyle = gradient;
		context.fillRect(0, 0, 1, 128);
		return streak;
	}

	/** The string that is close enough to be meant by a pointer at `x`. */
	#near(x) {
		const away = string => Math.abs(string.x - x);
		const nearest = this.#strings.reduce((best, string) => best === null || away(string) < away(best) ? string : best, null);
		return nearest !== null && away(nearest) <= Math.min(28, this.#width / STRINGS / 2 + 1) ? nearest : null;
	}

	/** The user presses on a string, if there is one. */
	#take(x, y) {
		const string = calm.matches ? null : this.#near(x);
		if (string === null)
			return false;
		this.#grab = { string, x, y, moved: false };
		this.#pull(x, y);
		return true;
	}

	/** The string goes where the pointer is, as far as it reaches. */
	#pull(x, y) {
		const grab = this.#grab;
		grab.moved ||= Math.hypot(x - grab.x, y - grab.y) > 4;
		this.#area.toggleAttribute("data-pulling", grab.moved);
		const { string } = grab;
		const picture = this.#width + 2 * this.#room;
		const least = Math.max(-this.#furthest, 3 - string.x);
		const most = Math.min(this.#furthest, picture - 3 - string.x);
		string.tones = [];
		string.held = { y: Math.min(this.#height, Math.max(0, y)), pull: Math.min(most, Math.max(least, x - string.x)) };
		this.#touched = true;
		this.#run();
	}

	/** The user lets go of the string. One that was only pressed is plucked. */
	#pluck() {
		const grab = this.#grab;
		this.#grab = null;
		this.#area.removeAttribute("data-pulling");
		if (grab === null || grab.string === null)
			return;
		const { pull } = grab.string.held;
		this.#release(grab.string, grab.moved ? pull : (pull < 0 ? -1 : 1) * Math.max(Math.abs(pull), this.#full * 0.8));
		this.#run();
	}

	/** The pointer moves: it takes along the strings it meets, and those it has pulled too far slip off. */
	#play(x, y) {
		const before = this.#pointer;
		this.#pointer = { x, y };
		if (this.#grab !== null) {
			if (this.#grab.string !== null)
				this.#pull(x, y);
			return;
		}
		if (calm.matches)
			return;
		this.#area.toggleAttribute("data-near", this.#near(x) !== null);
		if (before === null)
			return;
		const slips = this.#full / 2;
		for (const string of this.#strings) {
			const pull = x - string.x;
			if (string.held === null) {
				if ((before.x - string.x) * pull > 0 || before.x === x)
					continue;
				// Where between the two places the pointer met the string.
				const met = before.y + (y - before.y) * (string.x - before.x) / (x - before.x);
				string.held = { y: met, pull: 0 };
				string.tones = [];
			}
			if (Math.abs(pull) <= slips)
				string.held = { y, pull };
			else
				this.#release(string, Math.sign(pull) * slips);
			this.#touched = true;
		}
		this.#run();
	}

	#letGo() {
		this.#pointer = null;
		this.#grab = null;
		this.#area.removeAttribute("data-pulling");
		this.#area.removeAttribute("data-near");
		for (const string of this.#strings)
			if (string.held !== null)
				this.#release(string, string.held.pull);
		this.#run();
	}

	#quiet() {
		this.#waves = [];
		this.#grab = null;
		this.#area.removeAttribute("data-pulling");
		this.#area.removeAttribute("data-near");
		for (const string of this.#strings) {
			string.held = null;
			string.tones = [];
		}
	}

	/** A string slips off the pointer: it swings from the shape it was pulled into, and is heard. */
	#release(string, pull) {
		const at = Math.min(0.96, Math.max(0.04, string.held.y / this.#height));
		const high = 1 - at;
		string.held = null;
		string.age = 0;
		if (Math.abs(pull) < 1)
			return;
		// The tones that together have the shape of a string pulled aside at one place.
		const beats = 3.1 + high * 1.6 - string.low * 0.8;
		string.tones = Array.from({ length: OVERTONES }, (_, i) => i + 1).map(n => ({
			n, size: 2 * pull * Math.sin(n * Math.PI * at) / (n * n * Math.PI * Math.PI * at * (1 - at)),
			turn: 2 * Math.PI * beats * n, fade: 1.1 + n * 0.55 - string.low * 0.4,
		}));
		const length = 84 * 0.2 ** high * (0.8 + string.low * 0.45) * Math.min(1.35, Math.max(1, this.#width / 300));
		this.#waves.push({
			x: string.x, y: at * this.#height, length, depth: length * CYCLES, strength: Math.min(1.3, Math.abs(pull) / this.#full),
			radius: 0, size: 0, light: 0, outer: 0, inner: 0,
		});
		this.#waves.splice(0, this.#waves.length - Math.round(MOST_WAVES / this.#coarse));
	}

	#run() {
		if (!this.#frame && this.#isMoving())
			this.#frame = requestAnimationFrame(now => this.#tick(now));
	}

	#isPlayed() {
		return this.#touched || this.#waves.length > 0 || this.#strings.some(string => string.tones.length > 0);
	}

	#isMoving() {
		return !calm.matches && (this.#flowing || this.#drops.length > 0 || this.#isPlayed());
	}

	#tick(now) {
		this.#frame = 0;
		if (now - this.#last >= FRAME || this.#isPlayed()) {
			const passed = Math.min(0.1, (now - this.#last) / 1000);
			if (this.#waves.length > 0)
				this.#coarse = Math.min(3, Math.max(1, this.#coarse * (passed > 0.04 ? 1.15 : 0.97)));
			this.#last = now;
			this.#touched = false;
			this.#move(passed);
			this.#draw();
		}
		this.#run();
	}

	#move(passed) {
		for (const string of this.#strings) {
			string.age += passed;
			if (string.tones.length > 0 && string.tones.every(tone => Math.abs(tone.size) * Math.exp(-tone.fade * string.age) < 0.1))
				string.tones = [];
		}
		const far = Math.hypot(this.#width, this.#height);
		for (const wave of this.#waves) {
			wave.radius += 430 * passed;
			const left = wave.strength * Math.exp(-wave.radius / 420);
			wave.size = left * Math.min(8, wave.length * 0.16);
			wave.light = left;
			wave.outer = wave.radius ** 2;
			wave.inner = Math.max(0, wave.radius - wave.depth) ** 2;
		}
		this.#waves = this.#waves.filter(wave => wave.light > 0.1 && wave.radius - wave.depth < far);
		// Short enough for the shortest wave, and on whole pixels, so that no seams are seen between them.
		const shortest = this.#waves.reduce((least, wave) => Math.min(least, wave.length), 80);
		this.#piece = Math.max(1, Math.round(Math.min(shortest / 3, shortest / 5 * this.#coarse) * this.#scale)) / this.#scale;
		if (this.#flowing)
			this.#time += passed;
		const tip = this.#fraction * this.#height;
		if (this.#flowing && tip > 4)
			for (let i = 0; i < 5; i++)
				this.#drops.push({
					x: this.#room + 6 + Math.random() * (this.#width - 12), y: tip + 2, size: 0.4 + Math.random() ** 2 * 1.3,
					right: (Math.random() - 0.5) * 34, down: -16 - Math.random() * 62, age: 0,
				});
		for (const drop of this.#drops) {
			drop.age += passed;
			drop.x += drop.right * passed;
			drop.y += drop.down * passed;
			drop.down += 150 * passed;
		}
		this.#drops = this.#drops.filter(drop => drop.age < 0.8);
	}

	/** How far to the side the waves push what is at this place. */
	#push(x, y) {
		let push = 0;
		for (const wave of this.#waves) {
			const right = x - wave.x;
			const down = y - wave.y;
			const away = right * right + down * down;
			if (away >= wave.outer || away <= wave.inner)
				continue;
			const behind = wave.radius - Math.sqrt(away);
			push += wave.size * Math.sin(behind / wave.depth * Math.PI) * Math.sin(behind / wave.length * 2 * Math.PI);
		}
		return push;
	}

	#draw() {
		const context = this.#context;
		const { water, foam } = this.#colors();
		const tip = this.#fraction * this.#height;
		context.setTransform(this.#scale, 0, 0, this.#scale, 0, 0);
		context.clearRect(0, 0, this.#width + 2 * this.#room, this.#height);
		context.strokeStyle = water;
		context.lineJoin = "round";
		for (const string of this.#strings) {
			context.lineWidth = string.weight;
			if (string.tones.length > 0) {
				// Where it was just before, as the eye sees it.
				context.globalAlpha = 0.22;
				this.#line(string, 0.012);
				this.#line(string, 0.024);
			}
			context.globalAlpha = 0.62;
			this.#line(string, 0);
		}
		if (tip > 0) {
			const strength = this.#flowing ? 1 : 0.5;
			for (const thread of this.#threads) {
				// Uneven, as water is.
				const end = Math.min(this.#height, tip + (thread.phase % 13) - 6);
				const period = thread.length + thread.gap;
				const hit = this.#hits(thread.x);
				context.globalAlpha = thread.light * strength;
				for (let y = ((thread.phase + this.#time * thread.speed) % period) - thread.length; y < end; y += period)
					this.#water(thread, y, Math.min(end, y + thread.length), hit);
			}
			this.#mist(tip, foam, strength);
		}
		this.#rings(foam);
		context.fillStyle = foam;
		for (const drop of this.#drops) {
			context.globalAlpha = 0.9 * (1 - drop.age / 0.8);
			context.beginPath();
			context.arc(drop.x + this.#push(drop.x, drop.y), drop.y, drop.size, 0, Math.PI * 2);
			context.fill();
		}
		context.globalAlpha = 1;
	}

	/** From where to where waves cross the thread of water at `x`, from top to bottom. */
	#hits(x) {
		const hits = [];
		for (const wave of this.#waves) {
			const aside = (x - wave.x) ** 2;
			if (wave.outer <= aside)
				continue;
			const far = Math.sqrt(wave.outer - aside);
			const near = Math.sqrt(Math.max(0, wave.inner - aside));
			hits.push([wave.y - far, wave.y - near], [wave.y + near, wave.y + far]);
		}
		return hits.sort((a, b) => a[0] - b[0]);
	}

	/** A streak of water from `from` to `to`. Where waves cross it, it is drawn in short pieces that lean with them. */
	#water(thread, from, to, hits) {
		const context = this.#context;
		const piece = this.#piece;
		const part = (start, end) => {
			const top = Math.max(0, (start - from) / thread.length);
			context.drawImage(this.#streak, 0, 128 * top, 1, 128 * (end - start) / thread.length,
				-thread.width / 2, 0, thread.width, end - start);
		};
		let y = from;
		for (const [start, end] of hits) {
			if (end <= y)
				continue;
			if (start >= to)
				break;
			const first = Math.max(y, Math.floor(start / piece) * piece);
			if (first > y) {
				context.setTransform(this.#scale, 0, 0, this.#scale, thread.x * this.#scale, y * this.#scale);
				part(y, first);
				y = first;
			}
			let push = this.#push(thread.x, y);
			while (y < Math.min(end, to)) {
				const next = Math.min(to, (Math.floor(y / piece + 0.001) + 1) * piece);
				const after = this.#push(thread.x, next);
				context.setTransform(this.#scale, 0, (after - push) / (next - y) * this.#scale, this.#scale,
					(thread.x + push) * this.#scale, y * this.#scale);
				part(y, next);
				y = next;
				push = after;
			}
		}
		if (y < to) {
			context.setTransform(this.#scale, 0, 0, this.#scale, thread.x * this.#scale, y * this.#scale);
			part(y, to);
		}
		context.setTransform(this.#scale, 0, 0, this.#scale, 0, 0);
	}

	/** The waves themselves, barely there: they are mostly seen by what they move. */
	#rings(foam) {
		if (this.#waves.length === 0)
			return;
		const context = this.#context;
		// They end softly, not at the edge of the picture.
		const gradient = context.createLinearGradient(0, 0, this.#width + 2 * this.#room, 0);
		for (const [at, opacity] of [[0, "00"], [0.2, "ff"], [0.8, "ff"], [1, "00"]])
			gradient.addColorStop(at, foam + opacity);
		context.strokeStyle = gradient;
		for (const wave of this.#waves) {
			context.lineWidth = Math.max(1, wave.length * 0.06);
			for (let cycle = 0; cycle < CYCLES; cycle++) {
				const behind = (cycle + 0.25) * wave.length;
				if (behind >= wave.radius)
					break;
				context.globalAlpha = 0.26 * wave.light * Math.sin(behind / wave.depth * Math.PI);
				context.beginPath();
				context.arc(wave.x, wave.y, wave.radius - behind, 0, Math.PI * 2);
				context.stroke();
			}
		}
	}

	/** Where the water lands. */
	#mist(tip, foam, strength) {
		const context = this.#context;
		const half = this.#width / 2;
		context.save();
		context.translate(this.#room + half, tip);
		context.scale(1, Math.min(0.26, 22 / half));
		const gradient = context.createRadialGradient(0, 0, 0, 0, 0, half);
		gradient.addColorStop(0, foam);
		gradient.addColorStop(1, `${foam}00`);
		context.fillStyle = gradient;
		context.globalAlpha = (0.34 + Math.sin(this.#time * 5) * 0.03) * strength;
		context.fillRect(-half, -half, this.#width, this.#width);
		context.restore();
	}

	/** @param {number} ago so many seconds before now */
	#line(string, ago) {
		const context = this.#context;
		const tones = string.tones.map(({ n, size, turn, fade }) => {
			const age = Math.max(0, string.age - ago);
			return [n * Math.PI / this.#height, size * Math.exp(-fade * age) * Math.cos(turn * age)];
		});
		const step = this.#waves.length > 0 ? 3 : 10;
		context.beginPath();
		for (let y = 0; ; y = Math.min(this.#height, y + step)) {
			let x = string.x + this.#push(string.x, y);
			if (string.held !== null)
				x += string.held.pull * (y < string.held.y ? y / string.held.y : (this.#height - y) / (this.#height - string.held.y));
			for (const [bend, size] of tones)
				x += size * Math.sin(y * bend);
			if (y === 0)
				context.moveTo(x, y);
			else
				context.lineTo(x, y);
			if (y >= this.#height)
				break;
		}
		context.stroke();
	}
}
