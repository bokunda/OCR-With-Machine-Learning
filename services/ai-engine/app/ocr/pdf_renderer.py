import base64
from io import BytesIO
from pathlib import Path

import cv2
import numpy as np
from PIL import Image, ImageOps
import pymupdf

MAX_FILE_BYTES: int = 20_971_520
PDF_RENDER_DPI: int = 200
MAX_PAGE_SIDE_PX: int = 5000


class InvalidDocumentError(ValueError):
    """Raised when an uploaded file is empty, oversized, encrypted, corrupt, or unsupported."""


def encode_png_base64(bgr_image: np.ndarray) -> str:
    """Encode a BGR numpy image to a base64 PNG string."""
    ok, buf = cv2.imencode(".png", bgr_image)
    if not ok:
        raise RuntimeError("Failed to encode image page to PNG.")
    return base64.b64encode(buf.tobytes()).decode("ascii")


def load_document_pages(
    file_bytes: bytes,
    filename: str,
    max_pages: int = 10,
) -> tuple[list[np.ndarray], bool]:
    """Decode an image or render PDF pages into BGR arrays and export flag."""
    if not file_bytes:
        raise InvalidDocumentError("Uploaded file is empty (0 bytes).")
    if len(file_bytes) > MAX_FILE_BYTES:
        raise InvalidDocumentError(f"Uploaded file exceeds 20 MB limit ({len(file_bytes)} bytes).")

    ext = Path(filename or "").suffix.lower()
    is_pdf = file_bytes.startswith(b"%PDF-") or ext == ".pdf"

    if is_pdf:
        try:
            doc = pymupdf.open(stream=file_bytes, filetype="pdf")
        except Exception as exc:
            raise InvalidDocumentError(f"Invalid or corrupt PDF document: {exc}") from exc

        try:
            if doc.is_encrypted or doc.needs_pass or doc.page_count == 0:
                raise InvalidDocumentError("PDF is encrypted or contains zero pages.")

            pages: list[np.ndarray] = []
            limit = min(doc.page_count, max_pages)
            for page_idx in range(limit):
                page = doc.load_page(page_idx)
                # Oversized pages (posters, crafted media boxes) render at a lower DPI to bound memory.
                longest_side_pt = max(page.rect.width, page.rect.height)
                zoom = min(PDF_RENDER_DPI / 72, MAX_PAGE_SIDE_PX / longest_side_pt)
                pix = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False)
                rgb = np.frombuffer(pix.samples, dtype=np.uint8).reshape(pix.height, pix.width, pix.n)
                bgr = cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR).copy()
                pages.append(bgr)
            return pages, True
        except InvalidDocumentError:
            raise
        except Exception as exc:
            raise InvalidDocumentError(f"Failed to render PDF pages: {exc}") from exc
        finally:
            doc.close()

    try:
        with Image.open(BytesIO(file_bytes)) as img:
            img_format = (img.format or "").upper()
            transposed = ImageOps.exif_transpose(img)
            rgb_img = transposed.convert("RGB")
            rgb_array = np.asarray(rgb_img, dtype=np.uint8)
    except Exception as exc:
        raise InvalidDocumentError(f"Invalid or unsupported image file: {exc}") from exc

    if rgb_array.size == 0:
        raise InvalidDocumentError("Decoded image has zero pixels.")

    bgr_img = cv2.cvtColor(rgb_array, cv2.COLOR_RGB2BGR)
    needs_png_export = ext in {".tif", ".tiff"} or img_format == "TIFF"
    return [bgr_img], needs_png_export
