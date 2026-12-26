// Runs the browser tests and shows how far they are: each test as it finishes, a count every 30 seconds, and the
// totals, failures and slowest tests on the summary page of a GitHub Actions run.
//
// usage: node tools/e2e-progress/e2e.mjs [dotnet test options]     e.g. --no-build --filter FullyQualifiedName~RoutingTests
//
// The options are passed on to `dotnet test`, and so is its exit code. E2E_LABEL names the run in its output; the
// default is the browser.
import { spawn } from "node:child_process";
import { appendFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { createInterface } from "node:readline";
import { fileURLToPath } from "node:url";
import { Progress, countListed } from "./progress.mjs";

const interval = 30_000;
const project = join(dirname(fileURLToPath(import.meta.url)), "..", "..", "tests", "NetWasm.UI.E2E");
const options = process.argv.slice(2);
// The parser reads the English words.
const env = { ...process.env, DOTNET_CLI_UI_LANGUAGE: "en" };

/** Runs `dotnet test` and passes each output line to `onLine`. Resolves to the exit code. */
function dotnetTest(args, onLine) {
  return new Promise((resolve, reject) => {
    const child = spawn("dotnet", ["test", project, ...args], { env, stdio: ["ignore", "pipe", "inherit"] });
    createInterface({ input: child.stdout }).on("line", onLine);
    child.on("error", reject);
    // "close" comes after the last line was read; a process ended by a signal has no code.
    child.on("close", code => resolve(code ?? 1));
  });
}

// Listing first gives the total. If it fails, the run below reports why.
const listed = [];
await dotnetTest([...options, "--list-tests"], line => listed.push(line));

const progress = new Progress(`E2E ${process.env.E2E_LABEL || process.env.E2E_BROWSER || "chromium"}`, countListed(listed.join("\n")), Date.now());
const timer = setInterval(() => console.log(progress.status(Date.now())), interval);
const exitCode = await dotnetTest([...options, "--logger", "console;verbosity=normal"], line => {
  progress.line(line, Date.now());
  console.log(line);
});
clearInterval(timer);
console.log(progress.status(Date.now(), Infinity));

if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, progress.summary(Date.now()) + "\n");
process.exitCode = exitCode;
