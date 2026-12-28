# Vendored JavaScript

Served from `/assets/` (the site's Content Security Policy allows no CDN) and loaded only by the page
that uses it. `/assets/` is cached for a year, so give a file a new name when its contents change.

`three-0.188.0.min.mjs` holds the parts of [three.js](https://threejs.org) 0.188.0 (MIT, see
`three.LICENSE.txt`) that `site/Site.Client/Demos/three-cube.mjs` uses. To rebuild it, in an empty folder:

```sh
npm install three@0.188.0 esbuild@0.28.2
echo 'export { BoxGeometry, DirectionalLight, HemisphereLight, Mesh, MeshStandardMaterial, PerspectiveCamera, Raycaster, Scene, Vector2, WebGLRenderer } from "three";' > entry.mjs
npx esbuild entry.mjs --bundle --minify --format=esm --outfile=three-0.188.0.min.mjs
```
