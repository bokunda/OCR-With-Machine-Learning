export interface Point {
  x: number;
  y: number;
}

/** Clockwise from the top left. */
export type Corners = [Point, Point, Point, Point];

export interface Pixels {
  data: Uint8ClampedArray;
  width: number;
  height: number;
}

const MIN_SIDE = 0.05;

/** Whether the corners still make a sheet: in order, not crossed over and not pressed together. */
export function isSheet(corners: Corners): boolean {
  return corners.every((corner, i) => {
    const next = corners[(i + 1) % 4];
    const afterNext = corners[(i + 2) % 4];
    const turn = (next.x - corner.x) * (afterNext.y - next.y) - (next.y - corner.y) * (afterNext.x - next.x);
    return turn > 0 && Math.hypot(next.x - corner.x, next.y - corner.y) > MIN_SIDE;
  });
}

/** The size of the straightened page: as big as the longer of each pair of opposite sides. */
export function pageSize(corners: Corners): { width: number; height: number } {
  const [topLeft, topRight, bottomRight, bottomLeft] = corners;
  const side = (a: Point, b: Point) => Math.hypot(a.x - b.x, a.y - b.y);
  return {
    width: Math.max(1, Math.round(Math.max(side(topLeft, topRight), side(bottomLeft, bottomRight)))),
    height: Math.max(1, Math.round(Math.max(side(topLeft, bottomLeft), side(topRight, bottomRight)))),
  };
}

/**
 * Maps the unit square onto the corners: a point (u, v) of the page is at
 * ((a·u + b·v + c) / w, (d·u + e·v + f) / w) in the photo, where w = g·u + h·v + 1.
 */
export function squareToCorners([p0, p1, p2, p3]: Corners): [number, number, number, number, number, number, number, number] {
  const dx1 = p1.x - p2.x;
  const dx2 = p3.x - p2.x;
  const dy1 = p1.y - p2.y;
  const dy2 = p3.y - p2.y;
  const sumX = p0.x - p1.x + p2.x - p3.x;
  const sumY = p0.y - p1.y + p2.y - p3.y;
  const determinant = dx1 * dy2 - dx2 * dy1;
  const g = (sumX * dy2 - dx2 * sumY) / determinant;
  const h = (dx1 * sumY - sumX * dy1) / determinant;
  return [
    p1.x - p0.x + g * p1.x,
    p3.x - p0.x + h * p3.x,
    p0.x,
    p1.y - p0.y + g * p1.y,
    p3.y - p0.y + h * p3.y,
    p0.y,
    g,
    h,
  ];
}

/** Cuts the sheet out of the photo and flattens it. Corners are in pixels. */
export function straightenPixels(photo: Pixels, corners: Corners): Pixels {
  const { width, height } = pageSize(corners);
  const [a, b, c, d, e, f, g, h] = squareToCorners(corners);
  const source = photo.data;
  const page = new Uint8ClampedArray(width * height * 4);
  const maxX = photo.width - 1;
  const maxY = photo.height - 1;

  let target = 0;
  for (let row = 0; row < height; row++) {
    const v = (row + 0.5) / height;
    for (let column = 0; column < width; column++) {
      const u = (column + 0.5) / width;
      const w = g * u + h * v + 1;
      // Pixel centers are at half coordinates.
      const x = Math.min(Math.max((a * u + b * v + c) / w - 0.5, 0), maxX);
      const y = Math.min(Math.max((d * u + e * v + f) / w - 0.5, 0), maxY);
      const left = Math.floor(x);
      const top = Math.floor(y);
      const toRight = x - left;
      const toBottom = y - top;
      const topLeft = (top * photo.width + left) * 4;
      const topRight = left < maxX ? topLeft + 4 : topLeft;
      const down = top < maxY ? photo.width * 4 : 0;
      for (let channel = 0; channel < 3; channel++) {
        const above = source[topLeft + channel] * (1 - toRight) + source[topRight + channel] * toRight;
        const below = source[topLeft + down + channel] * (1 - toRight) + source[topRight + down + channel] * toRight;
        page[target + channel] = above * (1 - toBottom) + below * toBottom;
      }
      page[target + 3] = 255;
      target += 4;
    }
  }
  return { data: page, width, height };
}
