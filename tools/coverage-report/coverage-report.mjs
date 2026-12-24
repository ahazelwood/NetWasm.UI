// Summarizes the line and branch coverage of the libraries in src/ from the unit tests' Cobertura files.
// It only reports: there is no threshold, and it fails (exit 1) only when there is nothing to report.
//
// usage: node tools/coverage-report/coverage-report.mjs <results-dir> [--markdown <file>]
//
// <results-dir> is what the test runs were given as --results-directory. A line counts as covered when any test
// project runs it. Generated code (obj/) and code outside src/ are left out.
import { readdir, readFile, appendFile } from "node:fs/promises";
import { join, resolve, relative, isAbsolute } from "node:path";
import { fileURLToPath } from "node:url";

const args = process.argv.slice(2);
const markdown = args.includes("--markdown") ? args[args.indexOf("--markdown") + 1] : undefined;
const dir = args[0];
if (!dir || dir.startsWith("--")) {
  console.error("usage: coverage-report.mjs <results-dir> [--markdown file]");
  process.exit(2);
}
const src = resolve(fileURLToPath(import.meta.url), "../../../src");
const attribute = (tag, name) => tag.match(new RegExp(`\\s${name}="([^"]*)"`))?.[1];

// source file -> line number -> { hit, covered, branches }
const files = new Map();
let reports = 0;
for (const entry of await readdir(dir, { withFileTypes: true, recursive: true })) {
  if (!entry.isFile() || !entry.name.endsWith(".cobertura.xml")) continue;
  reports++;
  const xml = await readFile(join(entry.parentPath, entry.name), "utf8");
  let lines;
  for (const [tag] of xml.matchAll(/<(?:class|line)\s[^>]*>/g)) {
    if (tag.startsWith("<class")) {
      const path = relative(src, resolve(attribute(tag, "filename") ?? ""));
      lines = undefined;
      if (path.startsWith("..") || isAbsolute(path) || /[\\/]obj[\\/]/.test(path)) continue;
      const file = path.replaceAll("\\", "/");
      if (!files.has(file)) files.set(file, new Map());
      lines = files.get(file);
    } else if (lines) {
      const number = attribute(tag, "number");
      // condition-coverage="50% (1/2)": how many of the line's branches ran. The files don't say which ones, so for a
      // line that several projects run, the best of them counts.
      const [, covered = 0, branches = 0] = attribute(tag, "condition-coverage")?.match(/\((\d+)\/(\d+)\)/) ?? [];
      const line = lines.get(number) ?? { hit: false, covered: 0, branches: 0 };
      line.hit ||= Number(attribute(tag, "hits")) > 0;
      line.covered = Math.max(line.covered, Number(covered));
      line.branches = Math.max(line.branches, Number(branches));
      lines.set(number, line);
    }
  }
}

// One row per folder in src/, and the total.
const projects = new Map();
const total = { hit: 0, lines: 0, covered: 0, branches: 0 };
for (const [file, lines] of files) {
  const project = file.split("/")[0];
  if (!projects.has(project)) projects.set(project, { hit: 0, lines: 0, covered: 0, branches: 0 });
  for (const sum of [projects.get(project), total]) {
    for (const line of lines.values()) {
      sum.lines++;
      sum.hit += line.hit ? 1 : 0;
      sum.covered += line.covered;
      sum.branches += line.branches;
    }
  }
}
if (total.lines === 0) {
  console.error(`No coverage of src/ in ${dir} (${reports} .cobertura.xml files).`);
  process.exit(1);
}

const percent = (part, all) => (all === 0 ? "–" : `${((100 * part) / all).toFixed(1)}% (${part}/${all})`);
const row = (name, s) => `| ${name} | ${percent(s.hit, s.lines)} | ${percent(s.covered, s.branches)} |`;
const table = [
  "### Unit test coverage",
  `From ${reports} test ${reports === 1 ? "project" : "projects"}. Libraries that only the browser tests run are not listed.`,
  "",
  "| Project | Lines | Branches |",
  "|---|---:|---:|",
  ...[...projects].sort(([a], [b]) => (a < b ? -1 : 1)).map(([name, s]) => row(name, s)),
  row("**Total**", total),
  "",
].join("\n");
console.log(table);
if (markdown) await appendFile(markdown, table + "\n");
