"""Bounded PNG/JPEG image validation and metadata stripping."""
import base64
import io
import warnings

from sanitize import Failure

try:
    from PIL import Image, ImageOps
except ImportError:
    Image = ImageOps = None

MAX_IMAGE = 2 * 1024 * 1024
if Image is not None:
    Image.MAX_IMAGE_PIXELS = 12_000_000


def sanitize_image(image_b64, image_slots, image_mod=None, image_ops_mod=None):
    img = Image if image_mod is None else image_mod
    ops = ImageOps if image_ops_mod is None else image_ops_mod
    if img is None:
        raise Failure(503, 'Обработка изображений временно недоступна.')
    if not image_slots.acquire(blocking=False):
        raise Failure(503, 'Сервис занят. Повторите отправку позже.')
    try:
        raw = base64.b64decode(image_b64, validate=True)
        if len(raw) > MAX_IMAGE:
            raise ValueError()
        with warnings.catch_warnings():
            warnings.simplefilter('error', img.DecompressionBombWarning)
            with img.open(io.BytesIO(raw)) as im:
                if im.format not in ('PNG', 'JPEG') or im.width * im.height > img.MAX_IMAGE_PIXELS:
                    raise ValueError()
                im.load()
                # Rebuild pixels: EXIF/XMP/ICC and untrusted trailing bytes never survive.
                im = ops.exif_transpose(im).convert('RGB')
                pixels = img.new('RGB', im.size)
                pixels.paste(im)
                out = io.BytesIO()
                pixels.save(out, format='PNG')
                picture = out.getvalue()
                if len(picture) > 6 * 1024 * 1024:
                    raise ValueError()
                return picture
    except (ValueError, OSError, SyntaxError, img.DecompressionBombWarning, img.DecompressionBombError):
        raise Failure(400, 'Нужна корректная PNG/JPEG до 2 МБ и 12 мегапикселей.')
    finally:
        image_slots.release()
