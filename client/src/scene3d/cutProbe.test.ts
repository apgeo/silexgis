// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, describe, expect, it, vi } from 'vitest';

// Whether a real browser cuts is asked of a real browser, in the cut-away browser test. What is
// held here is what the check makes of each way it can turn out, above all that a check that could
// not be made is not taken for a cut that failed.
const LIBRARY = `uniform highp sampler2D u_clippingGridCellIndicesTexture;
bool vectorClip(vec2 uv);`;

/** The middle quarter of a four by four picture, red channel only, which is all that is read. */
function picture(inside: number, outside: number): Uint8Array {
  const pixels = new Uint8Array(4 * 4 * 4);
  for (let at = 0; at < 16; at++) {
    const [x, y] = [at % 4, Math.floor(at / 4)];
    pixels[at * 4] = x > 0 && x < 3 && y > 0 && y < 3 ? inside : outside;
  }
  return pixels;
}

/** A drawing context that accepts everything and answers with the given picture. */
function graphics(drawn: Uint8Array, answers: Record<string, unknown> = {}) {
  const loseContext = vi.fn();
  const told: Record<string, unknown> = {
    createProgram: {},
    createShader: {},
    getProgramParameter: true,
    getUniformLocation: {},
    isContextLost: false,
    getExtension: { loseContext },
    ...answers,
  };
  const gl = new Proxy(
    {},
    {
      get: (_, name: string) =>
        name === 'readPixels'
          ? (...args: unknown[]) => (args[6] as Uint8Array).set(drawn)
          : /^[A-Z]/.test(name)
            ? name
            : () => told[name],
    },
  );
  return { gl, loseContext };
}

const getContext = vi.spyOn(HTMLCanvasElement.prototype, 'getContext');

function browserGives(gl: unknown) {
  getContext.mockReset();
  getContext.mockReturnValue(gl as never);
}

/** A page of its own: the answer is kept for as long as one lives. */
async function groundCutWorks(library: unknown = LIBRARY): Promise<() => boolean | undefined> {
  vi.resetModules();
  const probe = await import('./cutProbe.ts');
  return () => probe.groundCutWorks(library);
}

afterEach(() => {
  getContext.mockReset();
});

describe('whether the ground can really be cut', () => {
  it('says yes when the opening and nothing else was cut, and lets the canvas go', async () => {
    const { gl, loseContext } = graphics(picture(255, 0));
    browserGives(gl);
    expect((await groundCutWorks())()).toBe(true);
    expect(loseContext).toHaveBeenCalledOnce();
  });

  it.each([
    ['nothing was cut', picture(0, 0)],
    ['everything was cut', picture(255, 255)],
  ])('says no when %s', async (_, drawn) => {
    const { gl, loseContext } = graphics(drawn);
    browserGives(gl);
    expect((await groundCutWorks())()).toBe(false);
    expect(loseContext).toHaveBeenCalledOnce();
  });

  it.each([
    ['the browser gives no second drawing context', () => null],
    ['the shader does not build', () => graphics(picture(0, 0), { getProgramParameter: false }).gl],
    ['the context was lost while drawing', () => graphics(picture(0, 0), { isContextLost: true }).gl],
  ])('does not say when %s', async (_, given) => {
    browserGives(given());
    expect((await groundCutWorks())()).toBeUndefined();
  });

  it('says no when the code that reads the outline was dropped from the built shader', async () => {
    browserGives(graphics(picture(0, 0), { getUniformLocation: null }).gl);
    expect((await groundCutWorks())()).toBe(false);
  });

  it('does not say when the library reads its outline from elsewhere', async () => {
    browserGives(graphics(picture(0, 0), { getUniformLocation: null }).gl);
    expect((await groundCutWorks('bool vectorClip(vec2 uv);'))()).toBeUndefined();
  });

  it('does not say, and asks for no canvas, when the library no longer has the code', async () => {
    browserGives(graphics(picture(255, 0)).gl);
    expect((await groundCutWorks(null))()).toBeUndefined();
    expect(getContext).not.toHaveBeenCalled();
  });

  it.each([
    ['said yes', () => graphics(picture(255, 0)).gl, true],
    ['said no', () => graphics(picture(0, 0)).gl, false],
    ['said nothing', () => null, undefined],
  ])('tries once a page, also after a try that %s', async (_, given, answer) => {
    // By the second time a scene may be on screen, and a context made beside it can empty it.
    browserGives(given());
    const ask = await groundCutWorks();
    expect(ask()).toBe(answer);
    expect(ask()).toBe(answer);
    expect(getContext).toHaveBeenCalledOnce();
  });
});
