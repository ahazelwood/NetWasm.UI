// The two things the page needs from the browser that NetWasm.UI does not wrap.

/** Calls `tick` before each frame the browser draws, with the milliseconds since the last one. */
export function onFrame(tick) {
  let last = performance.now();
  let id = requestAnimationFrame(function frame(now) {
    // A tab in the background draws no frames. Without the limit, coming back would jump minutes ahead.
    tick(Math.min(100, Math.max(0, now - last)));
    last = now;
    id = requestAnimationFrame(frame);
  });
  return { dispose() { cancelAnimationFrame(id); } };
}

export const prefersReducedMotion = () => matchMedia("(prefers-reduced-motion: reduce)").matches;
