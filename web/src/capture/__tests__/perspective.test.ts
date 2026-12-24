import { describe, expect, it } from 'vitest';
import { isSheet, squareToCorners, straightenPixels, type Corners, type Pixels } from '../perspective';

const corners: Corners = [
  { x: 10, y: 12 },
  { x: 88, y: 5 },
  { x: 95, y: 90 },
  { x: 4, y: 80 },
];

function map(u: number, v: number): [number, number] {
  const [a, b, c, d, e, f, g, h] = squareToCorners(corners);
  const w = g * u + h * v + 1;
  return [(a * u + b * v + c) / w, (d * u + e * v + f) / w];
}

describe('perspective', () => {
  it('maps the corners of the page onto the corners in the photo', () => {
    [map(0, 0), map(1, 0), map(1, 1), map(0, 1)].forEach(([x, y], i) => {
      expect(x).toBeCloseTo(corners[i].x, 6);
      expect(y).toBeCloseTo(corners[i].y, 6);
    });
  });

  it('puts the middle of the sheet where its diagonals cross', () => {
    const [x, y] = map(0.5, 0.5);
    const onDiagonal = (p: { x: number; y: number }, q: { x: number; y: number }) =>
      (q.x - p.x) * (y - p.y) - (q.y - p.y) * (x - p.x);
    expect(onDiagonal(corners[0], corners[2])).toBeCloseTo(0, 6);
    expect(onDiagonal(corners[1], corners[3])).toBeCloseTo(0, 6);
  });

  it('cuts out exactly the chosen pixels when nothing is slanted', () => {
    const photo: Pixels = { width: 6, height: 5, data: new Uint8ClampedArray(6 * 5 * 4) };
    for (let i = 0; i < 30; i++) photo.data.set([i * 8, 255 - i * 8, i, 255], i * 4);
    const page = straightenPixels(photo, [
      { x: 1, y: 1 },
      { x: 5, y: 1 },
      { x: 5, y: 4 },
      { x: 1, y: 4 },
    ]);
    expect([page.width, page.height]).toEqual([4, 3]);
    for (let y = 0; y < 3; y++) {
      for (let x = 0; x < 4; x++) {
        const at = (y * 4 + x) * 4;
        const from = ((y + 1) * 6 + x + 1) * 4;
        expect([...page.data.slice(at, at + 4)]).toEqual([...photo.data.slice(from, from + 4)]);
      }
    }
  });

  it('knows when the corners no longer make a sheet', () => {
    const sheet = corners.map(({ x, y }) => ({ x: x / 100, y: y / 100 })) as Corners;
    expect(isSheet(sheet)).toBe(true);
    expect(isSheet([sheet[1], sheet[0], sheet[2], sheet[3]])).toBe(false);
    expect(isSheet([sheet[0], sheet[0], sheet[2], sheet[3]])).toBe(false);
  });
});
