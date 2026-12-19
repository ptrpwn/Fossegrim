// The strings of the fiddle. What has played of the track falls along them as water, down to where the track is; below
// that they are still. Strings ring when the pointer crosses them.

const SPACING = 9;
const STEP = 10;
const FRAME = 1000 / 40;
const calm = matchMedia("(prefers-reduced-motion: reduce)");

/** A number from 0 to 1 that looks random and is the same for the same `i`. */
const scatter = i => {
	const value = Math.sin(i * 127.1 + 11.7) * 43758.5453;
	return value - Math.floor(value);
};

export class Fall {
	#canvas;
	#context;
	#strings = [];
	#threads = [];
	#streak = null;
	#drops = [];
	#width = 0;
	#height = 0;
	#fraction = 0;
	#flowing = false;
	#frame = 0;
	#last = 0;
	#time = 0;
	#pointer = null;

	constructor(canvas) {
		this.#canvas = canvas;
		this.#context = canvas.getContext("2d");
		new ResizeObserver(() => this.#resize()).observe(canvas);
		const area = canvas.parentElement;
		area.addEventListener("pointermove", event => this.#pluck(event.clientX - canvas.getBoundingClientRect().left));
		area.addEventListener("pointerleave", () => { this.#pointer = null; });
		calm.addEventListener("change", () => this.#draw());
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

	#resize() {
		const scale = devicePixelRatio || 1;
		const { width, height } = this.#canvas.getBoundingClientRect();
		if (width === 0 || height === 0)
			return;
		this.#width = width;
		this.#height = height;
		this.#canvas.width = Math.round(width * scale);
		this.#canvas.height = Math.round(height * scale);
		this.#context.setTransform(scale, 0, 0, scale, 0, 0);
		const count = Math.max(4, Math.floor(width / SPACING));
		const margin = (width - (count - 1) * SPACING) / 2;
		// Every fourth is one of the strings that are played; the thin ones between them only ring along.
		this.#strings = Array.from({ length: count }, (_, i) => ({
			x: margin + i * SPACING, weight: i % 4 === 1 ? 1.5 : 0.75, phase: scatter(i) * 100, swing: 0,
		}));
		// The water falls around the strings, some of it broad and slow, most of it fine and fast.
		this.#threads = Array.from({ length: Math.round(width * 0.85) }, (_, i) => {
			const broad = scatter(i + 500) ** 3;
			const length = 70 + scatter(i + 100) * 190;
			return {
				x: margin - 3 + scatter(i) * (width - 2 * margin + 6), width: 0.7 + broad * 3.6, length,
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

	#pluck(x) {
		const before = this.#pointer;
		this.#pointer = x;
		if (before === null || calm.matches)
			return;
		for (const string of this.#strings)
			if ((string.x - before) * (string.x - x) <= 0)
				string.swing = Math.min(5, 1.5 + Math.abs(x - before) * 0.25);
		this.#run();
	}

	#run() {
		if (!this.#frame && this.#isMoving())
			this.#frame = requestAnimationFrame(now => this.#tick(now));
	}

	#isMoving() {
		return !calm.matches && (this.#flowing || this.#drops.length > 0 || this.#strings.some(string => string.swing > 0.05));
	}

	#tick(now) {
		this.#frame = 0;
		if (now - this.#last >= FRAME) {
			const passed = Math.min(0.1, (now - this.#last) / 1000);
			this.#last = now;
			this.#move(passed);
			this.#draw();
		}
		this.#run();
	}

	#move(passed) {
		for (const string of this.#strings)
			string.swing *= Math.exp(-passed * 2.6);
		if (this.#flowing)
			this.#time += passed;
		const tip = this.#fraction * this.#height;
		if (this.#flowing && tip > 4)
			for (let i = 0; i < 5; i++)
				this.#drops.push({
					x: 6 + Math.random() * (this.#width - 12), y: tip + 2, size: 0.4 + Math.random() ** 2 * 1.3,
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

	#draw() {
		const context = this.#context;
		const { water, foam } = this.#colors();
		const tip = this.#fraction * this.#height;
		context.clearRect(0, 0, this.#width, this.#height);
		context.strokeStyle = water;
		for (const string of this.#strings) {
			context.globalAlpha = 0.5;
			context.lineWidth = string.weight;
			this.#line(string, 0, this.#height);
		}
		if (tip > 0) {
			const strength = this.#flowing ? 1 : 0.5;
			for (const thread of this.#threads) {
				// Uneven, as water is.
				const end = Math.min(this.#height, tip + (thread.phase % 13) - 6);
				const period = thread.length + thread.gap;
				context.globalAlpha = thread.light * strength;
				for (let y = ((thread.phase + this.#time * thread.speed) % period) - thread.length; y < end; y += period) {
					const part = Math.min(1, (end - y) / thread.length);
					context.drawImage(this.#streak, 0, 0, 1, 128 * part, thread.x - thread.width / 2, y, thread.width, thread.length * part);
				}
			}
			this.#mist(tip, foam, strength);
		}
		context.fillStyle = foam;
		for (const drop of this.#drops) {
			context.globalAlpha = 0.9 * (1 - drop.age / 0.8);
			context.beginPath();
			context.arc(drop.x, drop.y, drop.size, 0, Math.PI * 2);
			context.fill();
		}
		context.globalAlpha = 1;
	}

	/** Where the water lands. */
	#mist(tip, foam, strength) {
		const context = this.#context;
		const half = this.#width / 2;
		context.save();
		context.translate(half, tip);
		context.scale(1, Math.min(0.26, 22 / half));
		const gradient = context.createRadialGradient(0, 0, 0, 0, 0, half);
		gradient.addColorStop(0, foam);
		gradient.addColorStop(1, `${foam}00`);
		context.fillStyle = gradient;
		context.globalAlpha = (0.34 + Math.sin(this.#time * 5) * 0.03) * strength;
		context.fillRect(-half, -half, this.#width, this.#width);
		context.restore();
	}

	#line(string, from, to) {
		const context = this.#context;
		context.beginPath();
		if (string.swing <= 0.05) {
			context.moveTo(string.x, from);
			context.lineTo(string.x, to);
		} else {
			const now = performance.now() / 1000;
			for (let y = from; ; y = Math.min(to, y + STEP)) {
				const x = string.x + Math.sin((y / this.#height) * Math.PI) * string.swing * Math.sin(now * 46 + string.phase);
				if (y === from)
					context.moveTo(x, y);
				else
					context.lineTo(x, y);
				if (y >= to)
					break;
			}
		}
		context.stroke();
	}
}
