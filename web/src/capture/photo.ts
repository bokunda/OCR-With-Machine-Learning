import { straightenPixels, type Corners } from './perspective';

/** Enough for small print on a full page, and within what phone browsers can hold in a canvas. */
const MAX_PHOTO_SIDE = 3500;
/** The corners are looked for in a small copy, which is quick to send. */
const PREVIEW_SIDE = 900;

function draw(source: CanvasImageSource, width: number, height: number, maxSide: number): HTMLCanvasElement {
  const scale = Math.min(1, maxSide / Math.max(width, height));
  const canvas = document.createElement('canvas');
  canvas.width = Math.round(width * scale);
  canvas.height = Math.round(height * scale);
  const context = canvas.getContext('2d');
  if (!context) throw new Error('This browser cannot edit pictures.');
  context.imageSmoothingQuality = 'high';
  context.drawImage(source, 0, 0, canvas.width, canvas.height);
  return canvas;
}

export function toJpeg(canvas: HTMLCanvasElement, quality = 0.92): Promise<Blob> {
  return new Promise((resolve, reject) =>
    canvas.toBlob((blob) => (blob ? resolve(blob) : reject(new Error('The picture could not be saved.'))), 'image/jpeg', quality),
  );
}

/**
 * Loads a photo the right way up. Drawing it anew also leaves out what the phone wrote into the file, such as the place
 * where it was taken.
 */
export async function loadPhoto(file: File): Promise<HTMLCanvasElement> {
  const url = URL.createObjectURL(file);
  try {
    const image = new Image();
    image.src = url;
    await image.decode();
    return draw(image, image.naturalWidth, image.naturalHeight, MAX_PHOTO_SIDE);
  } finally {
    URL.revokeObjectURL(url);
  }
}

export function toPreview(photo: HTMLCanvasElement): Promise<Blob> {
  return toJpeg(draw(photo, photo.width, photo.height, PREVIEW_SIDE), 0.8);
}

/** Corners are fractions of the photo's width and height. */
export function straighten(photo: HTMLCanvasElement, corners: Corners): Promise<Blob> {
  const context = photo.getContext('2d')!;
  const page = straightenPixels(
    context.getImageData(0, 0, photo.width, photo.height),
    corners.map(({ x, y }) => ({ x: x * photo.width, y: y * photo.height })) as Corners,
  );
  const canvas = document.createElement('canvas');
  canvas.width = page.width;
  canvas.height = page.height;
  const target = canvas.getContext('2d')!;
  const pixels = target.createImageData(page.width, page.height);
  pixels.data.set(page.data);
  target.putImageData(pixels, 0, 0);
  return toJpeg(canvas);
}
