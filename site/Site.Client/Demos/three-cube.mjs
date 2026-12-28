// The only file that knows three.js. It owns the scene and the render loop.
let three;

// Imported on demand, so only a page that shows a scene downloads three.js. A URL made at run time keeps it out of
// the app's own bundle.
export async function load() {
  three ??= await import(new URL("/assets/three-0.188.0.min.mjs", document.baseURI).href);
}

export function prefersReducedMotion() {
  return matchMedia("(prefers-reduced-motion: reduce)").matches;
}

export function create(selector) {
  const container = document.querySelector(selector);
  const renderer = new three.WebGLRenderer({ antialias: true, alpha: true });
  renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
  container.append(renderer.domElement);

  const scene = new three.Scene();
  const camera = new three.PerspectiveCamera(45, 1, 0.1, 100);
  camera.position.z = 4;

  const light = new three.DirectionalLight(0xffffff, 2.5);
  light.position.set(2, 3, 4);
  scene.add(light, new three.HemisphereLight(0xffffff, 0x444466, 1.5));

  const mesh = new three.Mesh(new three.BoxGeometry(1.5, 1.5, 1.5), new three.MeshStandardMaterial({ roughness: 0.4 }));
  mesh.rotation.set(0.5, 0.6, 0);
  scene.add(mesh);

  const cube = { renderer, scene, camera, mesh, speed: 0, render: () => renderer.render(scene, camera) };
  cube.resize = new ResizeObserver(() => {
    const { clientWidth, clientHeight } = container;
    if (clientWidth === 0 || clientHeight === 0) return;
    renderer.setSize(clientWidth, clientHeight);
    camera.aspect = clientWidth / clientHeight;
    camera.updateProjectionMatrix();
    cube.render();
  });
  cube.resize.observe(container);
  return cube;
}

export function setColor(cube, color) {
  cube.mesh.material.color.set(color);
  if (cube.speed === 0) cube.render();
}

// The loop runs only while the cube turns.
export function setSpeed(cube, speed) {
  cube.speed = speed;
  let last;
  cube.renderer.setAnimationLoop(speed === 0 ? null : (now) => {
    const seconds = Math.min((now - (last ?? now)) / 1000, 0.1);
    last = now;
    cube.mesh.rotation.x += seconds * speed * 0.12;
    cube.mesh.rotation.y += seconds * speed * 0.2;
    cube.render();
  });
}

export function onClick(cube, handler) {
  const canvas = cube.renderer.domElement;
  const raycaster = new three.Raycaster();
  const listener = (event) => {
    const box = canvas.getBoundingClientRect();
    const x = ((event.clientX - box.left) / box.width) * 2 - 1;
    const y = 1 - ((event.clientY - box.top) / box.height) * 2;
    raycaster.setFromCamera(new three.Vector2(x, y), cube.camera);
    if (raycaster.intersectObject(cube.mesh).length > 0) handler();
  };
  canvas.addEventListener("click", listener);
  return { dispose: () => canvas.removeEventListener("click", listener) };
}

// three.js does not free GPU memory by itself.
export function destroy(cube) {
  cube.renderer.setAnimationLoop(null);
  cube.resize.disconnect();
  cube.mesh.geometry.dispose();
  cube.mesh.material.dispose();
  cube.renderer.dispose();
  cube.renderer.forceContextLoss();
  cube.renderer.domElement.remove();
}
