// Reads the console output of `dotnet test --logger "console;verbosity=normal"` and keeps the count. No I/O, so
// test/progress.test.mjs can check it without a browser.

// "  Passed Namespace.Class.Method(args) [396 ms]". A skipped test has no duration in some versions.
const result = /^ {2}(Passed|Failed|Skipped) (\S*\..*?)(?: \[([^\][]*)\])?\s*$/;
const units = { ms: 1, s: 1000, m: 60_000, h: 3_600_000 };

/** "1 m 3 s" → 63000; "< 1 ms" → 1. */
export function milliseconds(duration) {
  let total = 0;
  for (const [, value, unit] of duration.matchAll(/([\d.]+)\s*(ms|s|m|h)\b/g)) total += Number(value) * units[unit];
  return total;
}

/** One result, or null for any other line. */
export function parseResult(line) {
  const match = result.exec(line);
  if (!match || (match[1] !== "Skipped" && match[3] === undefined)) return null;
  return { outcome: match[1], name: match[2], ms: match[3] === undefined ? 0 : milliseconds(match[3]) };
}

/** How many tests `dotnet test --list-tests` printed: the indented lines after its heading. */
export function countListed(output) {
  const lines = output.split(/\r?\n/);
  const heading = lines.findIndex(line => line.startsWith("The following Tests are available:"));
  return heading < 0 ? 0 : lines.slice(heading + 1).filter(line => /^ {4}\S/.test(line)).length;
}

export function elapsed(ms) {
  const seconds = Math.floor(ms / 1000);
  return `${Math.floor(seconds / 60)}m${String(seconds % 60).padStart(2, "0")}s`;
}

const code = text => `\`${text.replaceAll("`", "'").replaceAll("|", "\\|")}\``;

export class Progress {
  /** @param {number} total the expected number of tests, 0 when unknown */
  constructor(label, total, startedAt) {
    this.label = label;
    this.total = total;
    this.startedAt = startedAt;
    this.lastAt = startedAt;
    this.results = [];
    this.failed = [];
    this.skipped = 0;
  }

  /** Takes one output line. Returns whether it was a test result. */
  line(text, now) {
    const test = parseResult(text);
    if (!test) return false;
    this.results.push(test);
    if (test.outcome === "Failed") this.failed.push(test);
    if (test.outcome === "Skipped") this.skipped++;
    this.lastAt = now;
    return true;
  }

  /** The line to print at a regular interval. It names the last finished test when none has finished for `quietMs`. */
  status(now, quietMs = 60_000) {
    const done = this.results.length;
    // A theory that isn't enumerated at discovery is listed once and runs many times, so the total can fall short.
    const count = done <= this.total ? `${done} of ${this.total}` : `${done}`;
    let text = `[${this.label}] ${count} done, ${this.failed.length} failed, ${elapsed(now - this.startedAt)}`;
    if (now - this.lastAt >= quietMs) {
      text += done
        ? `; none finished for ${elapsed(now - this.lastAt)}, the last was ${this.results[done - 1].name}`
        : "; no test has finished yet (the samples are published first)";
    }
    return text;
  }

  /** Markdown for the run's summary page. */
  summary(now, slowest = 10) {
    const passed = this.results.length - this.failed.length - this.skipped;
    const lines = [
      `### ${this.label}`, "",
      `${passed} passed, ${this.failed.length} failed, ${this.skipped} skipped in ${elapsed(now - this.startedAt)}`, "",
    ];
    if (this.failed.length) lines.push("**Failed**", "", ...this.failed.map(test => `- ${code(test.name)}`), "");
    const slow = [...this.results].sort((a, b) => b.ms - a.ms).slice(0, slowest);
    if (slow.length) {
      lines.push("<details><summary>Slowest tests</summary>", "", "| Test | Seconds |", "|---|---:|",
        ...slow.map(test => `| ${code(test.name)} | ${(test.ms / 1000).toFixed(1)} |`), "", "</details>", "");
    }
    return lines.join("\n");
  }
}
