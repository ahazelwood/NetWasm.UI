import { test } from "node:test";
import assert from "node:assert/strict";
import { Progress, countListed, elapsed, milliseconds, parseResult } from "../progress.mjs";

test("reads a result line", () => {
  assert.deepEqual(parseResult("  Passed NetWasm.UI.E2E.RoutingTests.Back_works [396 ms]"),
    { outcome: "Passed", name: "NetWasm.UI.E2E.RoutingTests.Back_works", ms: 396 });
  assert.deepEqual(parseResult("  Failed A.B.C(name: \"x [1]\", n: 2) [1 m 3 s]"),
    { outcome: "Failed", name: "A.B.C(name: \"x [1]\", n: 2)", ms: 63_000 });
  assert.deepEqual(parseResult("  Skipped A.B.C"), { outcome: "Skipped", name: "A.B.C", ms: 0 });
  assert.deepEqual(parseResult("  Skipped A.B.C [1 ms]\r"), { outcome: "Skipped", name: "A.B.C", ms: 1 });
});

test("ignores every other line", () => {
  for (const line of ["", "     Passed: 314", "Total tests: 314", "  Failed to start the server", "  Passed A.B.C",
    "[xUnit.net 00:04:55.92]     A.B.C [FAIL]", "   at A.B.C() in /_/x.cs:line 3", "Failed A.B.C [1 s]"])
    assert.equal(parseResult(line), null, line);
});

test("reads durations", () => {
  assert.equal(milliseconds("< 1 ms"), 1);
  assert.equal(milliseconds("15 s"), 15_000);
  assert.equal(milliseconds("1 h 2 m"), 3_720_000);
  assert.equal(elapsed(302_900), "5m02s");
});

test("counts the listed tests, not the lines around them", () => {
  assert.equal(countListed("Test run for x.dll\r\nThe following Tests are available:\r\n    A.B.C\r\n    A.B.D(n: 1)\r\n"), 2);
  assert.equal(countListed("No test matches the given testcase filter"), 0);
});

test("the status counts, and names the last test once nothing has finished for a while", () => {
  const progress = new Progress("E2E webkit", 3, 0);
  assert.equal(progress.status(30_000), "[E2E webkit] 0 of 3 done, 0 failed, 0m30s");
  assert.equal(progress.status(60_000),
    "[E2E webkit] 0 of 3 done, 0 failed, 1m00s; no test has finished yet (the samples are published first)");
  assert.equal(progress.line("  Passed A.B.C [1 s]", 70_000), true);
  assert.equal(progress.line("  Failed A.B.D [2 s]", 80_000), true);
  assert.equal(progress.line("  Error Message:", 80_000), false);
  assert.equal(progress.status(90_000), "[E2E webkit] 2 of 3 done, 1 failed, 1m30s");
  assert.equal(progress.status(140_000), "[E2E webkit] 2 of 3 done, 1 failed, 2m20s; none finished for 1m00s, the last was A.B.D");
});

test("the status leaves out a total that is unknown or too low", () => {
  const progress = new Progress("E2E chromium", 0, 0);
  progress.line("  Passed A.B.C [1 s]", 1_000);
  assert.equal(progress.status(2_000), "[E2E chromium] 1 done, 0 failed, 0m02s");
});

test("the summary lists failures and the slowest tests, safe inside a Markdown table", () => {
  const progress = new Progress("E2E firefox", 4, 0);
  progress.line("  Passed A.B.Quick [5 ms]", 1);
  progress.line("  Passed A.B.Slow(text: \"a|b`c\") [9 s]", 2);
  progress.line("  Failed A.B.Bad [2 s]", 3);
  progress.line("  Skipped A.B.Later", 4);
  const text = progress.summary(61_000, 2);
  assert.match(text, /2 passed, 1 failed, 1 skipped in 1m01s/);
  assert.match(text, /\*\*Failed\*\*\n\n- `A\.B\.Bad`/);
  assert.match(text, /\| `A\.B\.Slow\(text: "a\\\|b'c"\)` \| 9\.0 \|\n\| `A\.B\.Bad` \| 2\.0 \|\n\n<\/details>/);
  assert.doesNotMatch(text, /Quick/);
});

test("the summary of a run without results has no empty table", () => {
  assert.doesNotMatch(new Progress("E2E", 0, 0).summary(0), /Slowest|Failed\*/);
});
