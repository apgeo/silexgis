// SPDX-License-Identifier: AGPL-3.0-or-later

// Whether this browser's graphics really cut the ground away when they are told to.
//
// The library asks only whether there is WebGL 2. There are drivers that have it and still misread
// the outline of the opening: the shader finds no edges, no ground is removed and no error is
// raised. The Android emulators' driver is one, which answers 0 to `textureSize` for a sampler that
// was handed to a function. A scene that believes in the cut turns the ground's depth test on, so
// there the ground hides the whole cave. The only way to know is to cut something and look.

/** Around the library's own code, so that what goes wrong in the scene goes wrong here too. */
const fragment = (library: string) => `#version 300 es
precision highp float;
precision highp int;
${library}
in vec2 uv;
out vec4 colour;
void main() { colour = vectorClip(uv) ? vec4(1.0) : vec4(0.0, 0.0, 0.0, 1.0); }`;

/** One triangle over the whole canvas. */
const VERTEX = `#version 300 es
out vec2 uv;
void main() {
  uv = vec2(gl_VertexID == 1 ? 2.0 : 0.0, gl_VertexID == 2 ? 2.0 : 0.0);
  gl_Position = vec4(uv * 2.0 - 1.0, 0.0, 1.0);
}`;

const SIDE = 4;

/**
 * An opening over the middle quarter of the canvas, packed the way the library packs an outline:
 * a grid of one cell (its width, its height, where its edges end), the square's two upright edges,
 * and which outline each belongs to. Level edges are left out, as the library leaves them out.
 */
const OUTLINE: readonly { sampler: string; channels: 1 | 4; texels: readonly number[] }[] = [
  { sampler: 'u_clippingGridCellIndicesTexture', channels: 1, texels: [1, 1, 2, 0] },
  {
    sampler: 'u_clippingEdgeTexture',
    channels: 4,
    texels: [0.75, 0.25, 0.75, 0.75, 0.25, 0.75, 0.25, 0.25],
  },
  { sampler: 'u_clippingEdgePrimitiveIndicesTexture', channels: 1, texels: [0, 0] },
];
const OUTLINE_TEXTURE_WIDTH = 2;

let tried = false;
let known: boolean | undefined;

/**
 * True when a cut was tried and removed exactly what it should, false when it was tried and did
 * not, and undefined when it could not be tried: no second drawing surface to be had, or a library
 * whose code no longer fits this one. Not having been able to ask is no reason to take the cut
 * away from a browser that may well do it.
 *
 * Tried on a canvas of its own, which is let go of at once, and once for as long as the page lives,
 * whatever came of it. **Ask before the scene has its drawing context**: in some older Android
 * browsers a context made after the scene's leaves the scene's canvas one flat colour until it is
 * resized, however briefly the later one lived. That is also why an answer of undefined is kept: a
 * second try would be made beside a living scene.
 *
 * @param library the shader code the library cuts with, or whatever it has in that place.
 */
export function groundCutWorks(library: unknown): boolean | undefined {
  if (!tried) {
    tried = true;
    known = typeof library === 'string' ? tryCut(library) : undefined;
  }
  return known;
}

function tryCut(library: string): boolean | undefined {
  const canvas = document.createElement('canvas');
  canvas.width = SIDE;
  canvas.height = SIDE;
  const gl = canvas.getContext('webgl2');
  if (!gl) {
    return undefined;
  }
  try {
    return cutsTheMiddle(gl, library);
  } finally {
    // A browser keeps only a few drawing contexts and ends the oldest, which would be the scene's.
    gl.getExtension('WEBGL_lose_context')?.loseContext();
  }
}

function cutsTheMiddle(gl: WebGL2RenderingContext, library: string): boolean | undefined {
  const program = gl.createProgram();
  for (const [type, source] of [
    [gl.VERTEX_SHADER, VERTEX],
    [gl.FRAGMENT_SHADER, fragment(library)],
  ] as const) {
    const shader = gl.createShader(type);
    if (!shader) {
      return undefined;
    }
    gl.shaderSource(shader, source);
    gl.compileShader(shader);
    gl.attachShader(program, shader);
  }
  gl.linkProgram(program);
  if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
    return undefined;
  }
  gl.useProgram(program);

  for (const [unit, { sampler, channels, texels }] of OUTLINE.entries()) {
    const location = gl.getUniformLocation(program, sampler);
    if (!location) {
      // Code that never names this texture packs its outline some other way, and says nothing about
      // the driver. Code that names it and was built without it no longer reads the outline.
      return library.includes(sampler) ? false : undefined;
    }
    gl.activeTexture(gl.TEXTURE0 + unit);
    gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
    gl.texImage2D(
      gl.TEXTURE_2D,
      0,
      channels === 4 ? gl.RGBA32F : gl.R32F,
      OUTLINE_TEXTURE_WIDTH,
      texels.length / channels / OUTLINE_TEXTURE_WIDTH,
      0,
      channels === 4 ? gl.RGBA : gl.RED,
      gl.FLOAT,
      new Float32Array(texels),
    );
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
    gl.uniform1i(location, unit);
  }

  gl.viewport(0, 0, SIDE, SIDE);
  gl.drawArrays(gl.TRIANGLES, 0, 3);
  const pixels = new Uint8Array(SIDE * SIDE * 4);
  gl.readPixels(0, 0, SIDE, SIDE, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
  if (gl.isContextLost()) {
    return undefined;
  }
  const middle = (at: number) => at === 1 || at === 2;
  for (let y = 0; y < SIDE; y++) {
    for (let x = 0; x < SIDE; x++) {
      if (pixels[(y * SIDE + x) * 4] !== (middle(x) && middle(y) ? 255 : 0)) {
        return false;
      }
    }
  }
  return true;
}
